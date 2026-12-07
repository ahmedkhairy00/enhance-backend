# PROJECT_FACTS - Enhance API

Stage 0 discovery. Every line carries its source. `UNKNOWN` means there is no evidence in the repository yet.

## Stack

- fact: runtime target `net10.0` (source: Enhance.Api.csproj:5)
- fact: SDK installed locally 10.0.404 (source: `dotnet --info` in the build sandbox)
- fact: web framework ASP.NET Core minimal APIs (source: Program.cs:1-190)
- fact: ORM EF Core 10.0.15 (source: Enhance.Api.csproj package references)
- fact: auth ASP.NET Core Identity + JWT bearer (source: Program.cs, Features/Auth/TokenService.cs)
- fact: image processing SixLabors.ImageSharp 4.1.4 (source: Enhance.Api.csproj, Infrastructure/Media/ImagePipeline.cs)
- fact: email MailKit 5.0.0 (source: Enhance.Api.csproj, Infrastructure/Email/SmtpEmailSender.cs)
- fact: object storage AWSSDK.S3 4.1.4, S3-compatible (source: Infrastructure/Storage/S3StorageService.cs)
- fact: API docs Swashbuckle 11.0.1 at `/swagger` (source: Program.cs)
- fact: package manager NuGet, no lockfile committed (source: repository root)

## Commands

- install: `dotnet restore` (source: README.md)
- dev: `dotnet run --urls http://localhost:5080` (source: README.md)
- build: `dotnet build` (source: verified in sandbox, "Build succeeded")
- test: UNKNOWN - no test project exists yet
- lint: UNKNOWN - no analyzer configuration beyond the SDK defaults
- migrations: `dotnet ef migrations add <Name> --output-dir Data/Migrations` (source: Data/Migrations/20261207210115_InitialCreate.cs)

## Database

- fact: production engine SQL Server, provider `Microsoft.EntityFrameworkCore.SqlServer` (source: appsettings.json `Database:Provider`)
- fact: development engine SQLite file `App_Data/enhance.db` (source: appsettings.Development.json)
- fact: migrations are SQL Server only, applied at startup with `Database.MigrateAsync` (source: Data/DatabaseInitializer.cs)
- fact: development schema uses `EnsureCreated` (source: Data/DatabaseInitializer.cs)
- fact: tenant key `TenantId` on every tenant-owned table (source: Domain/*.cs, ITenantEntity)
- fact: isolation enforced by one global query filter per entity (source: Data/AppDbContext.cs, "Tenant isolation" block)
- fact: sandbox/template database UNKNOWN - no hosting SQL Server credentials yet

## Configuration and secrets

- fact: three environments Development, QA, Production (source: appsettings*.json)
- fact: secret names only, values supplied by the host: `ConnectionStrings__SqlServer`, `Jwt__Key`,
  `Storage__S3__AccessKey`, `Storage__S3__SecretKey`, `Email__Smtp__Host`, `Email__Smtp__UserName`,
  `Email__Smtp__Password`, `Seed__AdminPassword` (source: README.md, appsettings.QA.json, appsettings.Production.json)
- fact: local port 5080 (source: README.md, launch command)

## API

- fact: style REST, JSON, camelCase, enums as camelCase strings (source: Program.cs ConfigureHttpJsonOptions)
- fact: route groups registered in Program.cs: auth, properties, projects, media, leads, content, admin, campaigns
- fact: language contract `?lang=` then `Accept-Language` then default language (source: Common/Localization.cs ResolveAsync)
- fact: 31 route handlers across 8 endpoint files (source: Features/**/Endpoints.cs)

## Frontend

- fact: Angular consumer is the separate repository `enhance-web`, not yet built at the time of this file
- fact: CORS origins `http://localhost:4200` and `https://enhance-web.vercel.app` (source: appsettings.json `Cors:AllowedOrigins`)

## Design

- fact: design source is the Figma Make file `https://www.figma.com/make/xQxoVR9VpkbVqv3G9sUBqu/Enhance-Real-Estate-Website`
  reviewed through the running prototype (source: previous review, measurements recorded in the delivered PDF)
- fact: brand palette ink `#08090C`, cream `#F4EFE6`, gold `#C4973A`, radius 0 (source: prototype DOM inspection)
- fact: fonts Fraunces, DM Sans, DM Mono (source: prototype DOM inspection)

## Git

- fact: default branch `main` (source: `git init` default in this repository)
- fact: branch naming `<type>/<task-id>-<slug>` (source: this file, adopted for this project)

## Accepted deviations

- deviation: no local SQL Server. The per-task test database is SQLite (`App_Data/enhance.db`), copied per
  task by `scripts/task-init.sh`. The hosting SQL Server with `e2e_task_<id>` databases is not reachable yet,
  so the shared-database test path runs on SQLite and the SQL Server path is exercised by the migration only.
- deviation: sub agents are separate task agents that write `.md` reports and return them; the main agent
  writes the production code (source: user's workflow document, adaptation confirmed by the orchestrator).

## UNKNOWN list (needs an answer before the next stage)

1. Hosting SQL Server connection string and the sandbox database name for `e2e_task_<id>` clones.
2. monsterasp SMTP host, port and the sending domain (or Resend/SES instead).
3. The exact five languages: assumed en, ar, es, de, fr, seeded and switchable. Arabic and English are complete.
4. Final brand name (Enhance placeholder) and the production domain for both apps.
5. GitHub repository URLs for the two repositories; the GitHub account is connected but repository creation is
   not available to this agent.
6. Test framework choice: xUnit against the API or HTTP-level E2E only.
