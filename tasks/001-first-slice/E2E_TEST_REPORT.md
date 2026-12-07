# E2E test report - task 001

Environment: sandbox, `ASPNETCORE_ENVIRONMENT=Development`, SQLite `App_Data/enhance.db` (fresh, seeded),
API on `http://localhost:5080`, real HTTP calls. Date 2026-12-07, 22:58-23:01 EET.

| # | Request | Expected | Actual | Result |
| --- | --- | --- | --- | --- |
| 1 | GET `/api/health` | 200 ok | 200 `{"status":"ok","service":"enhance-api","version":"1.0.0.0"}` | PASS |
| 2 | GET `/api/content/site?lang=en` | pages, sections in order, nav, settings | 2 pages, 8 home sections in seed order, 5 nav labels, `brand.name=Enhance` | PASS |
| 3 | GET `/api/content/site?lang=ar` | Arabic text, `isRtl: true` | `isRtl: true`, hero in Arabic, Arabic nav | PASS |
| 4 | GET `/api/properties?pageSize=3` | 8 total, covers as absolute URLs | total 8, cover `http://localhost:5080/media/properties/...` | PASS |
| 5 | GET `/api/properties/palm-hills-villa` | media, variants, features | 2 media, 5 variants each, 4 features, LQIP data URI | PASS |
| 6 | GET `/api/projects` | 3 projects with counts | 2 / 1 / 2 properties, all with covers | PASS |
| 7 | POST `/api/auth/login` (seeded admin) | 200 + JWT | 200, token length 697 | PASS |
| 8 | GET `/api/admin/overview` with token | tenant counts | 8 properties, 3 projects, 6 leads, 2 users, 19 media, 172680 bytes | PASS |
| 9 | GET `/api/admin/overview` anonymous | 401 | 401 | PASS |
| 10 | GET `/api/admin/users` | users with roles | admin [Admin], sara [Editor] | PASS |
| 11 | GET `/api/admin/audiences` | counts | 2 users, 6 leads, 8 total | PASS |
| 12 | POST `/api/leads` valid | 201 + id | 201, status `new` | PASS |
| 13 | POST `/api/admin/campaigns` audience `everyone` | 201 | 201, id returned | PASS |
| 14 | POST `/api/admin/campaigns/{id}/send` | 202 queued | 202 `{"status":"queued"}` | PASS |
| 15 | GET `/api/admin/campaigns/{id}` after send | sent, one row per recipient | `sent`, total 8, sent 8, failed 0, 8 recipient rows | PASS |
| 16 | `outbox/` after send | one `.eml` per recipient | 8 files | PASS |
| 17 | GET `/api/properties` with `X-Tenant: nope` | 404 unknown tenant | 404 problem+json | PASS |
| 18 | Server log after the run | no unhandled exceptions | 0 `fail:` entries | PASS |

Not covered: SQL Server execution (no server available), SMTP delivery (no credentials), video transcode
(needs ffmpeg on the host), HTTP upload of a real image (the seed exercises the same pipeline in-process),
rate limiting.
