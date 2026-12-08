# E2E test report: viewings and the sales desk

Run on 2026-12-08 against a fresh SQLite database (`ConnectionStrings__Sqlite=Data Source=/tmp/fresh-viewings.db`)
so the seed path was exercised too, and against the existing development database for the booking conflicts.
API on `http://localhost:5081`, tenant header `X-Tenant: enhance`.

## Fresh database, seed and workspace

| # | Call | Expected | Actual | Pass |
| --- | --- | --- | --- | --- |
| 1 | `GET /api/health` | 200 ok | 200 `{"status":"ok"}` | yes |
| 2 | login `sara@enhance.local` | token | token, role Sales | yes |
| 3 | `GET /api/sales/workspace` as Sara | today 1, upcoming 2, open 4, overdue 1 | `{"today":1,"upcoming":2,"open":4,"overdue":1}`, first today `Nile View Penthouse 2026-12-08T10:00Z confirmed` | yes |
| 4 | `GET /api/admin/viewings` as admin | 4 seeded viewings, 1 unassigned | `{"total":4,"unassigned":1,"statuses":{"confirmed":2,"requested":2}}` | yes |
| 5 | `PUT /api/admin/viewings/{id}/owner` as Sara (Sales) | 403 | 403 | yes |
| 6 | `POST /api/me/avatar` multipart png as Sara | 200 with `avatarUrl` | 200 `http://localhost:5080/media/avatars/<id>/<hash>.webp` | yes |
| 7 | `POST /api/me/avatar` with a text file named `.png` | 400 | 400 "The file content is not a supported image or video, whatever its name says." | yes |
| 8 | `GET /api/admin/viewings` anonymous | 401 | 401 | yes |

## Booking, conflicts and validation

| # | Call | Expected | Actual | Pass |
| --- | --- | --- | --- | --- |
| 9 | `GET /api/viewings/availability?propertyId=&days=3` | grid in the tenant zone | `{"timeZone":"Africa/Cairo","slot":60,"count":26,"free":26}`, first slot `2026-12-08T11:00Z` = `Tue 8 Dec 13:00` local | yes |
| 10 | `POST /api/viewings` for the first free slot | 201, owner assigned, lead created | 201 `{"status":"requested","ownerName":"Sara Mansour","leadId":"1ed3fbd9-..."}` | yes |
| 11 | same slot booked again | 409 with alternatives | 409 "That time is no longer free. The next openings are Tue 8 Dec 14:00, 15:00, 16:00." | yes |
| 12 | `POST /api/viewings` at `2026-12-10T03:07:00Z` (off the grid) | 400 field error | 400 `{"startsAt":["Pick one of the offered times."]}` | yes |
| 13 | `GET /api/admin/viewings?mine=true` as Sara | only her appointments | 1 row, the booking from #10 | yes |
| 14 | `PATCH /api/admin/viewings/{id}/status {"status":"confirmed"}` as Sara | 200, status confirmed | 200 `{"status":"confirmed"}` | yes |
| 15 | `PATCH` with a transition the machine does not allow | 409 | 409 for `requested` to `completed` | yes |

## Notes

- Times are returned in UTC with an offset and shown in the tenant zone in the UI. `Africa/Cairo` in December is
  UTC+2, so 11:00Z reads as 13:00.
- The seed puts four viewings on the calendar (two confirmed, two requested, one of them unassigned) and routes
  four enquiries to the seeded salesperson with next steps, one of them overdue, so the desk is not empty on a
  brand new database.
- `Property` and `Viewing` both carry the tenant query filter; the model build is clean.
