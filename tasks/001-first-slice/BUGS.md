# Bugs - task 001

| ID | Title | Severity | Status |
| --- | --- | --- | --- |
| BUG-001 | SQLite cannot order by `DateTimeOffset`, property list returned 500 | High | Fixed |
| BUG-002 | Seeded page sections were never persisted | High | Fixed |
| BUG-003 | Campaign recipients stamped with an empty tenant, admin could not see them | High | Fixed |

## BUG-001
Repro: GET `/api/properties?pageSize=3` on SQLite. Expected 200. Actual 500
`NotSupportedException: SQLite does not support expressions of type 'DateTimeOffset' in ORDER BY clauses`.
Fix: in `AppDbContext`, when the provider is SQLite every `DateTimeOffset` property gets
`DateTimeOffsetToBinaryConverter`; SQL Server keeps native `datetimeoffset`. Re-tested: 200, 8 items.

## BUG-002
Repro: GET `/api/content/site`. Expected 8 home sections. Actual `sections: []`.
Cause: sections were created with `PageId` but never added to the page navigation, so EF never tracked them.
Fix: `SeedData.Section()` adds the section to `page.Sections` and sets `SortOrder = page.Sections.Count`.

## BUG-003
Repro: send a campaign, then GET `/api/admin/campaigns/{id}`. Expected 8 recipient rows. Actual 0.
Cause: the background worker ran outside the request pipeline, so `ITenantContext` was empty and recipients
were written with `TenantId = Guid.Empty`, which the tenant filter then hid.
Fix: `CampaignWorker` reads the campaign tenant in a probe scope, sets the tenant context in a fresh scope,
then resolves the `DbContext`. Re-tested: 8 rows, 8 sent, 0 failed.
