# Viewings and the sales desk

A viewing is a real appointment, not an enquiry. The visitor picks a property and a free time, the server puts
that time on the calendar of the salesperson who owns the property, and the appointment shows up on that
person's desk with the customer attached.

## The booking grid

Everything a customer can pick comes from `Viewings` in `appsettings.json`, read once by `ViewingSchedule`:

| Setting | Default | Meaning |
| --- | --- | --- |
| `TimeZone` | `Africa/Cairo` | The zone the working hours are expressed in. Times are stored in UTC. |
| `OpenHour` / `CloseHour` | 9 / 19 | The first slot starts at 09:00, the last one ends by 19:00. |
| `SlotMinutes` | 60 | Length of one viewing and the step of the grid. |
| `LeadTimeHours` | 2 | How much notice a booking needs. |
| `DaysAhead` | 14 | How far into the future the calendar opens. |
| `WorkingDays` | Monday to Saturday | Sunday is closed, which matches the office hours on the site. |

`GET /api/viewings/availability?propertyId=&days=` returns the grid for the next `days` days, each slot marked
`available` or not. A slot is unavailable when that property already has a requested or confirmed viewing in it.
The server never trusts the client with the grid: `POST /api/viewings` re-checks the same rules and rejects
anything off the grid with a field error on `startsAt`.

## Who owns the appointment

Booking reuses the lead router, so the appointment and the customer go to the same person:

1. the owner of the project the property belongs to, if it has one;
2. otherwise the advisor listed on the property;
3. otherwise the least loaded active salesperson.

That owner is written on both the lead (`OwnerId`, `RoutingReason`, `NextStep`, `NextStepDueAt`) and the viewing
(`OwnerId`), and the router's notification runs as it does for an enquiry. If nobody can be picked, the viewing
is created unassigned and a manager sees it in `unassignedViewings` on the sales workspace.

## Statuses

`requested` (the customer booked, nobody confirmed yet) to `confirmed`, `cancelled`; `confirmed` to `completed`,
`cancelled`, `no_show`; `cancelled` back to `requested`. Anything else is refused with 409, so the history stays
readable. Only the advisor whose calendar it is, or a manager, may change it.

## Endpoints

| Method | Path | Auth | Notes |
| --- | --- | --- | --- |
| GET | `/api/viewings/availability?propertyId=&days=` | public | the slot grid with `available` flags |
| POST | `/api/viewings` | public | books a slot, creates the lead, assigns the owner |
| GET | `/api/admin/viewings?from=&to=&mine=&status=` | staff | a manager sees the whole calendar, an advisor only their own |
| PATCH | `/api/admin/viewings/{id}/status` | staff | `{ status, reason }` with the transitions above |
| PUT | `/api/admin/viewings/{id}/owner` | manager | hands the appointment and its lead to another advisor |
| GET | `/api/sales/workspace?ownerId=` | staff | the desk: today, the next seven days, the customers owned, the counts |
| POST | `/api/me/avatar` | staff | multipart `file`, stores the photo and keeps only its URL on the person |

`GET /api/sales/workspace` returns `todayViewings`, `upcomingViewings`, `openCustomers`, `overdueFollowUps`,
`unassignedViewings` (managers only) plus the three lists behind them. A manager passes `ownerId` to open
somebody else's desk; an advisor asking for another desk gets 403.

## Avatar upload

`AvatarUrl` stays a string on the person. The endpoint takes the file as `IFormFile`, validates it by its bytes
(`FileTypeValidator`, not the extension or the declared content type), runs it through the image pipeline, stores
the smallest WebP variant through `IStorageService` and saves `storage.PublicUrl(key)` on the user. No binary
data is written to the database. `POST /api/admin/users/{id}/avatar` does the same for an admin, and
`POST /api/me/avatar` lets a signed in person set their own photo.

The storage provider is unchanged: local disk in development, the S3-compatible service configured under
`Storage:S3` elsewhere. A free S3-compatible tier can be dropped in without touching this code.

## Schema

`Viewings` is a new table. SQLite in development is created by `EnsureCreated`, so a database that already
exists gets the table from `Data/SchemaPatches.cs` at startup, guarded so a second start changes nothing. The
SQL Server script is in the same file. When EF migrations become available, generate the migration and delete
those scripts in the same commit.
