# Work log - task 001

## 1. Repository and toolchain (22:48)
- created `enhance-api`, installed .NET 10.0.404 SDK in the sandbox, added EF Core 10.0.15, Identity,
  JwtBearer, Swashbuckle 11, ImageSharp 4.1.4, MailKit 5, AWSSDK.S3 4.1.4.
- command: `dotnet build` -> pass.

## 2. Domain and data model (22:52)
- entities: AppUser, Property, PropertyFeature, Project, MediaAsset, MediaVariant, Lead, EmailCampaign,
  EmailRecipient, EmailSuppression, SitePage, SiteSection, SectionItem, SiteSetting, NavItem, Language,
  Translation, Tenant.
- relations: Project 1-* Property (SetNull), Property 1-* MediaAsset (Cascade), Property 1-* Feature,
  MediaAsset 1-* MediaVariant (unique label), Campaign 1-* Recipient, Page 1-* Section 1-* Item.

## 3. Multi-tenancy (22:55)
- `ITenantEntity` on every tenant-owned table; one query filter per entity in `AppDbContext`;
  `TenantResolutionMiddleware` (header, then subdomain, then default); a tenant row may carry its own
  connection string, which moves that tenant to its own database with no code change.

## 4. Localisation (22:56)
- `Language` + generic `Translation(LanguageCode, Namespace, EntityKey, Field, Value)`; entities keep a
  canonical value for fallback and search. Contract: `?lang=` > `Accept-Language` > default.

## 5. Media pipeline (22:53)
- ImageSharp: auto-orient, WebP at 400/800/1200/1600/2400 without upscaling, 24 px LQIP as data URI.
- video: ffmpeg poster + 720p H.264, guarded; failure recorded on the asset.
- storage: local (development) or S3-compatible (production); never `wwwroot`.

## 6. Email (22:54)
- MailKit SMTP sender, file sender for development, background campaign worker with per-recipient rows,
  suppression list, unsubscribe token and `List-Unsubscribe` header.

## 7. Endpoints (22:56)
- 31 handlers across auth, properties, projects, media, leads, content, admin, campaigns.

## 8. Seed (22:57)
- one tenant, five languages, two users, 9 settings, 5 nav items, 2 pages, 14 sections, 12 section items,
  3 projects, 8 properties, 6 leads, 86 translations, 19 media assets generated through the real pipeline.

## 9. E2E (22:58-23:01)
- see `E2E_TEST_REPORT.md`; three bugs found and fixed, see `BUGS.md`.

## Next
- Frontend repository `enhance-web`: design tokens, shared components, pages consuming these endpoints.
