# Production settings and the first run

Everything the site needs to come up on MonsterASP with a real SQL Server database, and what has to happen on the
first start. Secrets are never written here: they live in the vault and are set from there.

## What the API does when it starts

1. Applies the SQL Server migrations in `Data/Migrations`.
2. Applies `Data/SchemaPatches` (additive columns, no-op when they are already there).
3. Seeds demo data **only** when `Seed:Enabled` is true. Production sets it to `false`.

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
| `Seed__Enabled` | `false` |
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
2. **Create the first admin through signup, not the seed.** Production has no users and no demo data. One call creates
   the workspace, its trial subscription and the first admin:

   ```
   POST /api/auth/signup
   { "workspaceName": "...", "slug": "...", "email": "...", "password": "...", "fullName": "..." }
   ```

   The slug is the workspace's public identity; the trial is 14 days on the Growth plan, no card, and the data stays
   when it ends.
3. **Sign in** on the admin URL with that account and set the brand name, the languages and the site content. Nothing
   the site shows is hard-coded in the frontend, so this is configuration rather than a deploy.
4. **Check `/api/health`** returns `{"status":"ok"}`.
5. **Never turn `Seed__Enabled` on in production.** It creates the demo tenant with `admin@enhance.local` and sample
   properties, which is exactly the account that must not exist on a real site.

## Still missing before this is a real site

- the R2 values (account id, bucket, access key id, secret access key, public base) to move media off local disk;
- SMTP credentials, so email campaigns and password resets leave the server;
- the final hostname, for `Jwt__Issuer`, `Cors__AllowedOrigins__0` and `Storage__PublicBaseUrl`;
- the Vercel site, with `API_BASE_URL` pointing at this API.
