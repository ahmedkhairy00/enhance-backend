# Enhance API

Backend for the Enhance real-estate platform: property catalogue, media pipeline, admin back office,
multi-language content and email campaigns. ASP.NET Core on .NET 10, EF Core, SQL Server in production,
SQLite for local development, object storage for media, SMTP for email.

## Run it locally

```bash
# .NET 10 SDK required
dotnet restore
dotnet run --urls http://localhost:5080
```

Development uses SQLite (`App_Data/enhance.db`), writes media to `storage/` and email to `outbox/`.
The first run creates the schema and seeds one tenant, five languages, an admin user, three projects,
eight properties with generated media, six leads and the site content in English and Arabic.

Four demonstration workspaces, two in Egypt and two in the UAE, come with a seed of their own. It is **off**
unless you turn it on: set `Seed__DemoTenants=true`, and only on a demonstration box. Their sixteen accounts share
passwords that are written in this repository, which is why the switch defaults to off and why production refuses it
outright.

Each one has an admin, two brokers and a sales manager, a project and five properties with Arabic
translations. `docs/DEPLOY_SETTINGS.md` describes what each switch creates on its own; the logins are the ones
in `Data/DemoTenantSeed.cs`.

Swagger UI: http://localhost:5080/swagger

Seeded admin: `admin@enhance.local`, password from `Seed:AdminPassword`. A fresh database with no `Seed:AdminPassword` set is not seeded at all, and the demo workspaces only appear when `Seed:DemoTenants` is deliberately turned on. Production refuses demo tenants even when asked.

## Configuration

`appsettings.json` holds structure only. Environments override it:

| File | Used when |
| --- | --- |
| `appsettings.Development.json` | `ASPNETCORE_ENVIRONMENT=Development` (SQLite, local storage, file email) |
| `appsettings.QA.json` | `ASPNETCORE_ENVIRONMENT=QA` (SQL Server, S3, SMTP) |
| `appsettings.Production.json` | `ASPNETCORE_ENVIRONMENT=Production` (SQL Server, S3, SMTP) |

Secrets are never in the repository. Each environment file leaves the secret values empty and they are
supplied by the host as environment variables, which override appsettings:

```
ConnectionStrings__SqlServer
Jwt__Key
Storage__S3__AccessKey
Storage__S3__SecretKey
Email__Smtp__Host
Email__Smtp__UserName
Email__Smtp__Password
Seed__AdminPassword
```

For local work, `dotnet user-secrets set "Jwt:Key" "..."` works instead.

## Database

- Provider is chosen by `Database:Provider` (`SqlServer` or `Sqlite`).
- SQL Server migrations live in `Data/Migrations` and are applied at startup (`Database.Migrate`).
- SQLite development schema is created with `EnsureCreated`; the migrations are SQL Server only.
- Multi-tenancy: every tenant-owned table carries `TenantId`. A global query filter per entity in
  `AppDbContext` is the only place isolation is enforced. `TenantResolutionMiddleware` resolves the tenant
  per request from `X-Tenant`, then the subdomain, then `Tenancy:DefaultSlug`. A tenant row with a
  `ConnectionString` moves that tenant to its own database without a code change.

## Endpoints

Public:

| Method | Path | Notes |
| --- | --- | --- |
| GET | `/api/health` | status, version |
| GET | `/api/content/languages` | active languages |
| GET | `/api/content/site?lang=ar` | settings, navigation, pages, sections, items in the requested language |
| GET | `/api/content/pages/{slug}` | one page |
| GET | `/api/properties` | filters: `q, type, status, city, minPrice, maxPrice, beds, featured, sort, page, pageSize, lang` |
| GET | `/api/properties/{slug}` | detail with media, variants, features |
| GET | `/api/projects`, `/api/projects/{slug}` | projects and their properties |
| POST | `/api/leads` | enquiry form; `company` is a honeypot |
| GET | `/api/public/unsubscribe?token=` | one-click unsubscribe |
| GET | `/api/viewings/availability?propertyId=&days=` | free viewing slots for a property, in the tenant's working hours |
| POST | `/api/viewings` | book a viewing; creates the customer and assigns the advisor |

Admin (`Authorization: Bearer <token>`):

| Method | Path | Notes |
| --- | --- | --- |
| POST | `/api/auth/login` | returns JWT + user |
| GET | `/api/auth/me` | current user |
| POST | `/api/auth/signup` | start a workspace on the 14 day Growth trial, no card |
| GET | `/api/admin/overview` | counts across the tenant |
| GET/POST | `/api/admin/users` | list and create staff |
| PATCH | `/api/admin/users/{id}/active` | enable or disable |
| GET | `/api/admin/audiences` | user, lead and total counts |
| GET | `/api/admin/tenants` | tenants and whether they use a dedicated database |
| POST | `/api/admin/media` | multipart `file` + `propertyId` or `projectId` |
| GET | `/api/admin/leads` | lead inbox |
| GET | `/api/admin/viewings` | the viewing calendar; a manager sees all, an advisor their own |
| PATCH | `/api/admin/viewings/{id}/status` | confirm, complete, cancel or mark a no-show |
| PUT | `/api/admin/viewings/{id}/owner` | manager: hand the viewing and its customer to another advisor |
| GET | `/api/sales/workspace` | the salesperson's desk: today, the week, their customers and counts |
| POST | `/api/me/avatar` | multipart `file`; stores the photo and keeps only the URL on the user |
| POST | `/api/admin/campaigns` | create campaign (`audience`: users, leads, everyone, custom) |
| POST | `/api/admin/campaigns/{id}/send` | queue and send to the whole audience |
| GET | `/api/admin/content/missing?language=ar` | untranslated fields |
| POST | `/api/admin/content/translations` | upsert translations |

## Trial and subscription

A new workspace starts on a 14 day trial of the Growth plan with no card. Nothing is deleted when the trial ends:
the workspace goes read-only and comes back the moment it subscribes. The rules, the signup call and the verified
responses: [docs/TRIAL_AND_BILLING.md](docs/TRIAL_AND_BILLING.md).

## Viewings and the sales desk

A viewing is an appointment, not an enquiry. The visitor picks a free slot, the server puts it on the calendar of
the salesperson who owns the property (project owner, then the property's advisor, then the least loaded), and
the appointment appears on that person's desk at `/api/sales/workspace` with the customer attached.
Working hours, slot length, notice period and how far ahead bookings open live under `Viewings` in
`appsettings.json`. Details, statuses and the endpoint list: [docs/VIEWINGS_AND_SALES.md](docs/VIEWINGS_AND_SALES.md).

## Media pipeline

Every upload is stored once and processed synchronously:

- Images: EXIF auto-orient, then WebP at 400, 800, 1200, 1600 and 2400 px (no upscaling), plus a 24 px
  placeholder as a base64 data URI.
- Video: poster frame at 1 s through the same image pipeline, plus a 720p H.264 rendition. Requires
  `ffmpeg` on the host (`Media:FFmpegPath`).
- Storage: `Local` writes to `storage/` and serves it at `/media/{key}`; `S3` works with R2, B2 or S3
  (`Storage:S3:*`). Uploads never go into `wwwroot`.

## Email

`Email:Provider` is `File` (writes `.eml` files to `outbox/`, used in development) or `Smtp` (MailKit).
Campaigns are sent by a background worker that resolves the tenant, batches recipients, records one row per
recipient, honours the suppression list and adds a `List-Unsubscribe` header.

## Deploy to monsterasp.net

1. Set `ASPNETCORE_ENVIRONMENT=Production` in the panel.
2. Add the environment variables listed above (connection string, JWT key, storage keys, SMTP credentials).
3. Publish: `dotnet publish -c Release -o ./publish`, upload `publish/`, and point the site to
   `Enhance.Api.dll` (monsterasp runs ASP.NET Core through its IIS module; a `web.config` with
   `AspNetCoreModuleV2` is generated by the SDK publish).
4. Allow the Vercel frontend origin in `Cors:AllowedOrigins`.

## Plans and limits

Plans are platform level (`Plan`, `PlanFeature`), the subscription is per tenant (`Subscription`, tenant key on the
row like every other table). The limits live in one place, `Infrastructure/Subscriptions/EntitlementService.cs`:
property, project, user, storage and language limits are checked there, and the write endpoints ask it instead of
counting rows themselves. Seeded plans: Starter 2,900 EGP / $59, Growth 7,900 EGP / $159, Scale 19,900 EGP / $399.

## Uploads

Two paths, both validated by content rather than by file name (`Infrastructure/Media/FileTypeValidator.cs` reads the
magic bytes and decodes the image with ImageSharp):

- `POST /api/admin/media` one shot, for small files.
- `POST /api/admin/uploads` starts a resumable session, `PUT /api/admin/uploads/{id}/parts/{index}` sends one 10 MB
  part, `POST /api/admin/uploads/{id}/complete` reassembles, checks the SHA-256 the client sent, validates the
  assembled file and only then runs the WebP pipeline. Abandoned sessions and their parts are removed after 24 hours
  by `UploadCleanupService`.

## Roles

Five roles, each enforced by a policy rather than by a label: `Admin`, `Manager`, `Sales`, `Editor`, `Customer`.
`Staff` = Admin, Manager, Sales, Editor; `Manager` = Admin, Manager; `Admin` = Admin. Reports require `Manager`,
user and plan management require `Admin`.

## Component permissions

`ComponentPermission` holds one row per component key and role or user. `GET /api/permissions/me` resolves it for the
signed in person: their own override, then their role's, then visible. The Angular directive `*nxVisible="'site.testimonials'"`
reads that answer. The registry of addressable keys is `Features/Permissions/ComponentRegistry.cs`.

## Documents

| File | What it holds |
| --- | --- |
| `.workflow/WORKFLOW.md` | how the work is done: schema patches, the browser checks, the report format |
| `docs/ASSISTANT_FLOW.md` | the assistant: questions, matching, what the lead carries |
| `docs/AD_PLATFORM_CONSTRAINTS.md` | Egyptian advertising rules and the approval fields they require |
| `docs/PRICING.md` | the pricing model and the market survey behind it |

## Licence

Proprietary. See `LICENSE`.
