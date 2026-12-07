# Task 001 - First working slice end to end

## Goal
A running API that the Angular frontend can consume: data model with relations, media pipeline,
auth, property and project endpoints, admin list and bulk email, multi-language content, multi-tenancy.

## Requirements (from the user, 2026-12-07)
1. .NET + SQL Server, real relations between entities.
2. Object storage for media; SMTP email from inside the application.
3. Admin area: see everything and everyone; send one email to all of them in one go.
4. Every frontend screen reads from the API; nothing hardcoded.
5. A presentation layer for the product itself, API driven.
6. Localisation: five languages, backend text translated per language, `lang` or `Accept-Language`, documented fallback.
7. Multi-tenancy: tenant per request through middleware, tenant key on every table, isolation in one place, path to a dedicated database.
8. Three environments with secrets outside the repository.

## Acceptance criteria
- [x] `dotnet build` succeeds on .NET 10.
- [x] API starts on SQLite and seeds a full demo tenant.
- [x] Property list, property detail, project list and content endpoints return real data.
- [x] Content and property text return in Arabic when `lang=ar`, English by default.
- [x] Login returns a JWT; admin endpoints reject anonymous calls with 401.
- [x] Media upload produces five WebP variants and a 24 px placeholder.
- [x] A campaign sends to the whole audience and records one row per recipient.
- [x] Unknown tenant returns 404; tenant header is echoed on the response.
- [x] SQL Server migration generated.
- [ ] Frontend (separate repository, next task).

## Out of scope
Payments, CRM integration, video transcoding verification on the host (needs ffmpeg), the Angular app itself.

## Open questions
See `.workflow/PROJECT_FACTS.md` UNKNOWN list.
