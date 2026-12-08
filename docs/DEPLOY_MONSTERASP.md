# Deploying the API to MonsterASP.NET

Written before the first deploy, from their own documentation and from what this repository actually needs. Nothing
here has been executed against a real site yet.

## Release builds

`dotnet publish` used to fail on ImageSharp 4 ("No Six Labors license found"). On 8 Dec 2026 ImageSharp was replaced
with **Magick.NET** (`Magick.NET-Q8-AnyCPU`, Apache License 2.0), which keeps both jobs the product depends on: decoding
a file to prove it really is an image before anything is stored, and resizing to WebP for the stored copy and its five
renditions. TIFF, BMP, GIF, PNG, JPEG and WebP all still decode.

Publish for this host with a single runtime, which keeps the payload small because the any-CPU package otherwise ships
native binaries for every platform:

```
dotnet publish Enhance.Api.csproj -c Release -r win-x64 --self-contained false -o publish
```

That produces about 56 MB. Publishing without `-r` produces about 358 MB because all platform runtimes are copied.
Do not trim the assembly or the Magick.NET native assets: image decoding is a native library.

## What the host provides (read from their docs, 8 Dec 2026)

- Windows Server 2025 with IIS, one application per website. Current .NET versions are supported on Free and Premium,
  including .NET 10, which is what this project targets.
- SQL Server (2025) hosted, MySQL and PostgreSQL. Automatic **daily** database backups are a Premium feature; backups
  are kept 14 days, with separate disaster-recovery copies for up to 31 days. There are **no log backups and no
  point-in-time restore**.
- Environment variables and `web.config` (including URL Rewrite) are supported, which is what the settings below rely on.
- Not supported: Python, Docker, .NET Aspire, SSH, command-line git on the server, Redis.
- Starting another executable from the site is restricted. **FFmpeg is allowed on Premium plans only.** With storage on
  R2 and `Media:VideoMode=Passthrough` (see `docs/DEPLOY_R2.md`) the API never calls FFmpeg, so this restriction no
  longer affects video uploads and Free is enough. Only turning transcoding back on would need Premium. PDF generation
  does not use an external program (QuestPDF runs in-process), so it is unaffected.

## Publish

The chosen route is **Git deploy**: the control panel pulls this repository, runs `dotnet publish` on their server and
copies the compiled output into `/wwwroot`. Repository, branch, project path and the protected files list are in
`docs/DEPLOY_SETTINGS.md`. On the Free plan the deploy is manual (Pull latest, then Build & publish); deploy on push is a
Premium feature.

Web Deploy from GitHub Actions is the alternative and needs `dotnet publish -c Release -r win-x64 --self-contained false`
plus the four secrets listed in the same document. Either way the site's application pool must run .NET 10.

## Settings the API needs

Set these as environment variables in the control panel, not in a committed file. `__` is the section separator.

| Setting | Value |
| --- | --- |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ConnectionStrings__SqlServer` | `Server=<host>;Database=<db>;User Id=<user>;Password=<password>;TrustServerCertificate=True;MultipleActiveResultSets=True` |
| `Jwt__Key` | 32+ random characters. Never reuse the development key. |
| `Jwt__Issuer` | the API's public URL, e.g. `https://<site>.runasp.net` |
| `Jwt__Audience` | `enhance-web` |
| `Storage__Provider` | `Local` for the first deploy; `S3` (Cloudflare R2) once the bucket values exist. Full list in `docs/DEPLOY_SETTINGS.md`, R2 specifics in `docs/DEPLOY_R2.md` |
| `Storage__S3__Bucket` / `__ServiceUrl` / `__AccessKey` / `__SecretKey` / `__PublicBaseUrl` | the R2 values from the vault, only when `Provider=S3`. The API will not start while any of them is empty |
| `Storage__PublicBaseUrl` | the public media base: the site's own URL while storage is local, the R2 public host afterwards |
| `Email__Provider` | `Smtp` |
| `Email__Smtp__Host` / `__Port` / `__UserName` / `__Password` | the mailbox he supplies |
| `Email__FromAddress` / `Email__FromName` | the sender the product shows |
| `Email__PublicWebUrl` | the Vercel site URL |
| `Email__PublicApiUrl` | the API's public URL (unsubscribe and tracking links) |
| `Cors__AllowedOrigins__0` | the Vercel origin, exactly as the browser sends it |
| `Media__VideoMode` | `Passthrough`, so video is stored as sent and FFmpeg is not needed on the host |

`appsettings.Production.json` starts with `Storage__Provider=Local` so the first deploy can run before the R2 bucket
exists, and carries the R2 shape with empty credentials for the switch afterwards. With `Provider=S3` the API refuses
to start while any of the five `Storage__S3__*` values is empty rather than failing on the first upload.

## First admin user

`Seed__Enabled` is `false` in Production, so a fresh database has no users and nobody can sign in. The way in is the
signup endpoint, which creates the workspace, the trial subscription and the first admin in one call:

```
POST /api/auth/signup
{ "workspaceName": "...", "slug": "...", "email": "...", "password": "...", "fullName": "..." }
```

## What a shared host changes about behaviour

- **Recycling kills long jobs.** The three background services (campaign sender, lead follow-ups, upload cleanup) stop
  when the application pool recycles or idles out. Each of them reads its work from the database, so a restart resumes,
  but a send that is halfway through a campaign is interrupted: the campaign row is left `Sending` and needs to be
  recovered on startup. That recovery is not written yet.
- **Keep the app warm** (their always-on / idle timeout setting, or a ping), otherwise the workers only run while
  someone is using the site.
- **No point-in-time restore.** The retention he asked for has to come from mirroring their daily `.bak` files over the
  FTP account they provide for exactly that, plus our own retention. That work is not written yet.
- **Database size cap**: 1 GB on Free, up to 50 GB on Premium. Media files live on disk, not in the database, so the
  database grows with records, not with photos.
- **Media lives in R2, not on the site.** Their website backup therefore no longer covers uploads; the bucket is the
  copy of record. Only a site configured with `Storage__Provider=Local` keeps uploads inside the site folder, and then
  the daily website backup covers them as long as `Storage__LocalRoot` stays inside it.
