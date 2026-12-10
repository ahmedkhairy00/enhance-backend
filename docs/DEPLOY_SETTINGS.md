# Production settings and the first run

Everything the site needs to come up on MonsterASP with a real SQL Server database, and what has to happen on the
first start. Secrets are never written here: they live in the vault and are set from there.

## What the API does when it starts

1. Applies the SQL Server migrations in `Data/Migrations`.
2. Applies `Data/SchemaPatches` (additive columns, no-op when they are already there).
3. Seeds the owner's workspace when `Seed:Enabled` is true, which is the default in every environment. Production
   sets it explicitly to `true`. Outside Development the seed never invents an admin password: on a fresh database
   without `Seed__AdminPassword` the whole seed is skipped, one warning says why, and the API starts and serves with
   no workspace rather than refusing to start.
4. Seeds the four demo workspaces only when `Seed:DemoTenants` is deliberately true. It is false in the shipped
   configuration and a missing value reads as false, so a normal start never creates them.

Steps 3 and 4 run **after** the API is already answering requests, five seconds after it starts, in the background.
They are the slow, heavy part of a first start (the seed photographs alone run through the image pipeline and write
over a hundred files), and on a small host that work can outlast the hosting module's startup limit or run out of
memory. A seed that fails there costs one error line in the log and a site that keeps serving; it never becomes a
site that will not start. The next start tries again, and every step is idempotent. `Seed:Media` (default `true`)
decides whether the seed stores its photographs at all: with it off the catalogue is seeded without images and the
site falls back to its bundled pictures.

### The two switches

They are separate on purpose, and neither one implies the other. `Seed__Enabled` defaults to **on**;
`Seed__DemoTenants` defaults to **off**, so a start that sets nothing creates the owner's workspace and none of the
demo ones.

| | `Seed__Enabled` off | `Seed__Enabled` on (default) |
| --- | --- | --- |
| **`Seed__DemoTenants` on (asked for on purpose)** | The four demo workspaces and nothing else. | The owner's workspace and the four demo workspaces. |
| **`Seed__DemoTenants` off (default)** | Nothing is seeded. | The owner's workspace only, exactly as it was before the demo workspaces existed. |

What a bare production start does, stated plainly: it creates the workspace the site resolves at its own host, with
`admin@enhance.local` and the password `Seed__AdminPassword` supplies. It does not create the demo workspaces. If
`Seed__AdminPassword` is missing on a fresh database, nothing is seeded at all (no tenant row, no demo workspaces), a
single warning is logged, and the API starts normally: a site with an empty catalogue can be fixed by setting the
variable and restarting, an API that will not start cannot. On a database that already holds the owner's workspace the
seed exits early, so nothing is duplicated; the demo seeder only creates slugs that are absent. The owner's workspace
is never renamed, given a demo user, or otherwise touched.

`Tenancy__DefaultSlug` is the slug the owner's workspace is created with, and it has to be the first label of the
site's own host: production sets it to `enahnce`, which is the host the API answers on. A workspace with any other
slug cannot be reached from that host, because a request is resolved by its host label before anything else.

Each demo workspace is created once. Where one already exists the seeder logs that and moves on, so a restart costs
nothing and creates no duplicate.

### The revision passes that run inside the seed

Three passes run at the end of the seed, each behind its own switch, each idempotent, and each rewriting a field only
when the stored text is still exactly what an earlier seed wrote. Anything a person has typed is left alone and
counted in the log.

| Switch | Default | What it does |
| --- | --- | --- |
| `Seed__LandingCopy` | on | Rewrites the platform's landing and "what we offer" pages to the current copy, in five languages, on a database seeded before that copy existed. |
| `Seed__CatalogueRename` | on | Moves the seeded catalogue off the real developers' compound names it used to carry onto the invented ones the seed writes now. |
| `Seed__BackfillTranslations` | **off** | `report` counts the menu and second-page rows a workspace is missing in Arabic, Spanish, French and German and writes nothing; `true` writes them. |

### Finding and removing the demo workspaces

The marker is the slug prefix. Every demo workspace's slug starts with `demo-`, and every demo user's address ends in
`@demo-<company>.example`:

```sql
SELECT Id, Slug, Name FROM Tenants WHERE Slug LIKE 'demo-%';
```

Every row a workspace owns carries its tenant key, so one predicate reaches all of it. Hard-deleting by hand has to
follow the foreign keys, in this order, all with `WHERE TenantId IN (SELECT Id FROM Tenants WHERE Slug LIKE 'demo-%')`:
`EmailRecipients` (through its campaign), `EmailCampaigns`, `EmailSuppressions`, `Viewings`, `Leads`,
`MediaVariants` (through its asset), `MediaAssets`, `PropertyFeatures`, `Properties`, `Projects`, `Translations`,
`SectionItems`, `SiteSections`, `SitePages`, `SiteSettings`, `NavItems`, `ComponentPermissions`, `UploadSessions`,
`Subscriptions`, then `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserLogins` and `AspNetUserTokens` for the demo
users, `AspNetUsers`, and last the four `Tenants` rows.

Consequence worth knowing: the schema work happens before the server starts listening. A wrong connection string
therefore means the site does not start at all (IIS shows a 500.30 style error), not a failing request later. That is
the clearest signal that the string is wrong, and it is why the connection string is the first thing to get right.

## Settings for the site

Set these in the MonsterASP control panel under the website's settings, as environment variables. `__` separates
sections.

| Setting | Value |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ConnectionStrings__SqlServer` | `Server=<host>;Database=<name>;User Id=<user>;Password=<from the vault>;TrustServerCertificate=True;MultipleActiveResultSets=True` |
| `Jwt__Key` | the vault entry "Enhance JWT signing key (production)" (64 random characters, never in chat) |
| `Jwt__Issuer` | the site's own URL, `https://<site host>` |
| `Jwt__Audience` | `enhance-web` |
| `Jwt__ExpiryMinutes` | `240` |
| `Storage__Provider` | `Local` for the first deploy, `S3` once the R2 values exist |
| `Storage__LocalRoot` | `storage` (inside the site folder, so their website backup covers it) |
| `Storage__PublicBaseUrl` | `https://<site host>` while storage is local; the R2 public base afterwards |
| `Media__VideoMode` | `Passthrough` (no FFmpeg on a Free plan) |
| `Media__WorkspaceQuotaBytes` | `3221225472` (3 GB) while storage is local; `8589934592` once media lives in R2 |
| `Swagger__Enabled` | `false` |
| `Seed__Enabled` | `true` |
| `Seed__DemoTenants` | `false`; leave it unset and it stays off |
| `Seed__Media` | unset; the default is `true` (set `false` to seed without photographs) |
| `Tenancy__DefaultSlug` | `enahnce` (the first label of the site's own host) |
| `Cors__AllowedOrigins__0` | the Vercel site origin, exactly as the browser sends it |
| `Email__Provider` | `File` until SMTP credentials exist, then `Smtp` |
| `Email__PublicWebUrl` / `Email__PublicApiUrl` | the Vercel site URL and the site's own URL |

Why the numbers look like that:

- **3 GB media quota on the Free plan.** Free gives 5 GB of website storage in total, and the published app is about
  56 MB. 3 GB leaves room for the app, logs and their own files. The quota moves to 8 GB when media moves to R2.
- **Video passthrough.** The Free plan does not allow starting FFmpeg, so videos are stored as sent. The upload path
  streams them through a temp file rather than into memory, because the Free plan gives the site 256 MB of RAM and a
  200 MB video in memory would be the end of it.
- **Swagger off.** The API docs would otherwise be public in production.

## Who receives the scheduled report

The report email goes to the workspace's Admins and Managers and to nobody else: Sales, Editors and Customers are
never recipients. Two things about the switch decide who actually gets it, and both are deliberate:

- **A person who is both an Admin and a Manager is governed by the Admin row.** Permission rows are read in the order
  Admin, Manager, Sales, Editor, Customer, and the first role with a row for `admin.reports.scheduled` decides, so
  switching the report off for Manager does not reach an admin who is also a manager.
- **`admin.reports` and `admin.reports.scheduled` are independent.** The first hides the reports screen; the second
  decides who the email reaches. Someone can receive the report by email while the reports module is off for them, and
  the other way round. That is why there are two: a workspace can mail the numbers to a manager who does not work in
  the console.

## The PDF, and the QuestPDF licence

Contracts are printed to PDF on the server by QuestPDF, in-process, so the host needs no external program. The
licence is set in exactly one line, in `Infrastructure/Pdf/ContractPdfWriter.cs`:

    QuestPDF.Settings.License = LicenseType.Community;

QuestPDF's Community licence is free for a company whose annual revenue is under one million US dollars. Above that
it requires a paid licence, and the change is that one line. It is deliberately not an appsettings key: it is a
company-wide fact about the business, not a per-environment setting, and a key that could be set to the wrong value on
one host is worse than a line in the code where the renderer is. The three IBM Plex Sans Arabic weights the Arabic
contracts need are embedded in the assembly under `Assets/fonts`, so a host does not need them installed.

## Publishing with Web Deploy

From the publish folder produced by `dotnet publish -c Release -r win-x64 --self-contained false -o publish`:

```
msdeploy.exe -verb:sync -source:contentPath="C:\path\to\publish" ^
  -dest:contentPath="<site id>",computerName="https://<site id>.siteasp.net:8172/msdeploy.axd?site=<site id>",userName="<site id>",password="<from the vault>",authType="Basic" ^
  -enableRule:DoNotDeleteRule -verbose
```

`DoNotDeleteRule` matters: `sync` normally deletes files on the server that are not in the folder you send, which
would take `wwwroot\storage` (every uploaded image) with it. The cost is that files from an older build stay behind
until they are deleted by hand.

## The first run, in order

1. **The site starts** and the migrations run. If it does not come up, the connection string is the first suspect:
   check it against the panel, keeping in mind that the app needs the **local** connection string, not the remote one.
2. **Check `/api/health`** returns `{"status":"ok"}`. Health answers before any workspace exists, so it is the
   right thing to check on a fresh deployment.
3. **Create the first workspace through signup, not the seed.** Production has no users and no demo data. One call
   creates the workspace, its trial subscription and the first admin:

   ```
   POST /api/auth/signup
   { "companyName": "Enhance", "fullName": "...", "email": "...", "password": "..." }
   ```

   The slug is generated from `companyName` and cannot be chosen: lowercase, and anything that is not a letter or a
   digit becomes a dash, so "Enhance" becomes `enhance` and "Enhance Real Estate" becomes `enhance-real-estate`. The
   trial is 14 days on the Growth plan, no card, and the data stays when it ends.
4. **The slug has to match the host.** A request to `enhance.runasp.net` is resolved by its first label, so the site
   only finds its workspace when the slug is `enhance`; the web app sends the same value as the `X-Tenant` header. A
   workspace with any other slug cannot be reached from the deployed site, so the company name has to read exactly
   like the subdomain.
5. **Sign in** on the admin URL with that account and set the brand name, the languages and the site content. Nothing
   the site shows is hard-coded in the frontend, so this is configuration rather than a deploy.
6. **Seeding runs in production, on purpose.** It creates the workspace the site resolves at its host, with the
   admin whose password is `Seed__AdminPassword`. On a database that is already seeded it exits early and changes
   nothing. `Seed__Enabled=false` is the way to stop it.
7. The four demonstration workspaces are never seeded unless `Seed__DemoTenants` is turned on by hand, and
   production refuses even then. Their accounts share passwords that are in this repository.

## Still missing before this is a real site

- the R2 values (account id, bucket, access key id, secret access key, public base) to move media off local disk;
- SMTP credentials, so email campaigns and password resets leave the server;
- the Vercel site URL, for `Cors__AllowedOrigins__0` and `Email__PublicWebUrl`; the API host itself is known
  (`https://enhance.runasp.net`) and belongs in `Jwt__Issuer`, `Storage__PublicBaseUrl` and `Email__PublicApiUrl`;
- the Vercel site, with `API_BASE_URL` pointing at this API.

## How this repository gets deployed

Deployment is **Git deploy in the MonsterASP control panel**: their server pulls this repository, runs `dotnet publish`
itself, and copies only the compiled output into `/wwwroot`. There is no deploy workflow in this repository, and no Web
Deploy credentials are needed.

Git deploy settings for the site:

| Field | Value |
| --- | --- |
| GitHub repository URL | `https://github.com/ahmedkhairy00/enhance-backend.git` |
| Branch to deploy | `main` |
| Deployment type | `Build .NET app` |
| Project to build | `Enhance.Api.csproj` (the only project, at the repository root) |
| Protected files | `storage/` |

Three things worth knowing about how their publish behaves:

- **Files the repository does not track are left alone.** `storage/` (every uploaded image), `App_Data/` and `outbox/`
  are in `.gitignore`, so a deploy does not touch them. Listing `storage/` under Protected files makes that explicit.
- **Deploy on push is a Premium feature.** On the Free plan the deploy is manual: Control Panel -> Git deploy -> Pull
  latest, then Build & publish. The GitHub Actions workflow below still checks every pull request, so what gets merged is
  known to build; it just does not push to the host.
- **The build runs with whatever .NET SDK their server has.** Their platform documents .NET 10 support, which is what
  `net10.0` needs. If a build ever fails with `NETSDK1045` ("current .NET SDK does not support targeting .NET 10"), the
  cause is the SDK on the build server, not this repository.

Their `dotnet publish` does not pass a runtime identifier, so the output carries the native libraries of every platform
(about 358 MB instead of 56 MB). It works as it is; if their build page ever offers extra arguments, `-r win-x64
--self-contained false` brings it down to 56 MB.

## CI

`.github/workflows/ci.yml` runs on every pull request and on main: restore, Release build, and a `win-x64` publish with
the shared runtime. A publish that would fail at deploy time therefore fails on the pull request.

The web app is checked separately in its own repository, and Vercel builds and deploys it from GitHub.
