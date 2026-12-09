# Quality gates

What has to be true before a change reaches `main`, and before a build reaches a customer. The suite lives in
`tests/Enhance.Api.Tests` and runs against a real HTTP server and a real database, not against mocks.

## Run it

```bash
dotnet test tests/Enhance.Api.Tests
```

SQLite is the default so the suite runs anywhere. To prove the same suite on the database we ship:

```bash
export TEST_DB_PROVIDER=SqlServer
export TEST_SQLSERVER_CONNECTION='Server=...;Database=enhance_tests;User Id=...;Password=...'
dotnet test tests/Enhance.Api.Tests
```

The factory sets its configuration as process environment variables before the host is built, because the signing
key is read while the builder is created. It seeds one owner workspace, signs a second workspace up through the
public endpoint, and puts the demo tenants off.

## Gates on every change

| Gate | What it proves | Where |
| --- | --- | --- |
| Builds | The API compiles with the test project excluded from the API assembly | `Enhance.Api.csproj` |
| Route coverage | Every route the API exposes is in the manifest, and every manifest row exists. Every route that is not anonymous answers 401 without a token; every anonymous route does not | `RouteCoverageTests` |
| Authentication | Signup, login, refresh, password change, the trial offer, duplicate email, token-only workspace binding | `AuthTests` |
| Tenant boundary | Another workspace's property, project, lead, campaign, upload, user and settings are unreachable by id, and a header cannot move a signed-in person into another workspace | `TenantIsolationTests` |
| Authorization | Each of the six roles against the platform console, the component permissions, and the staff routes | `PlatformConsoleTests`, `DashboardAndScopingTests` |
| SQL injection | Every text input and every query parameter, including the public site, the public trial offer and the property search and filters: the request is answered as data or refused by validation, no database error leaks, and the row count and stored value prove nothing moved | `InjectionTests` |
| Stored and reflected XSS | Payloads in property title and description, project text, site text, workspace name, a person's name and a visitor's enquiry round-trip as text; search and filter echoes stay inside JSON | `XssTests` |
| Response hardening | JSON content type, `nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Content-Security-Policy` on `/api`, and error bodies that carry only a title, status and trace id | `SecurityHeadersTests` |
| Plan limits | A capped workspace is refused at the cap on users, projects and campaigns, and the refusal names the limit | `PlanLimitTests` |
| Component switches | A component switched off is refused by the API, not only hidden on the screen, and the permission screen itself cannot be switched off for the role that would then be locked out | `ComponentSwitchTests` |
| Rules | Role ordering, paging clamps, slug generation, email and phone validation | `UnitRulesTests` |

A change that fails any of these does not merge. If a gate is wrong, fix the gate in the same change and say why in
the pull request.

## Gates on a release

1. `dotnet test tests/Enhance.Api.Tests` green, on SQLite and on SQL Server (`TEST_DB_PROVIDER=SqlServer`).
2. `dotnet ef migrations has-pending-model-changes` reports no pending changes. Schema patches that only exist for
   an additive column still need the snapshot migration committed with them.
3. One Admin per workspace: run section A of `scripts/workspace-admins.sql`. A workspace with two Admins or none
   is a decision for the platform, and the platform console is the only place that changes an Admin.
4. Demo identities already in the database: run section A of `scripts/demo-identities.sql` and neutralise what it
   finds (see `docs/DEMO_IDENTITIES.md`). Turning the switch off does not disable accounts that were seeded before.
5. Production configuration: `Seed__DemoTenants` is off. The seeder refuses demo tenants in Production even when
   asked, and logs the refusal; the switch defaults to off everywhere. `Seed__AdminPassword` is not the value from
   the README.
6. `Cors__AllowedOrigins__*` names the exact front-end origins, no wildcard. `Jwt__Key` is at least 32 characters
   and differs from every other environment.
7. The public site answers on its address and `Tenancy__DefaultSlug` matches the site id, or every public request
   answers `Unknown tenant`.
8. The front end renders every value from the API through Angular interpolation. No `innerHTML`, no
   `bypassSecurityTrustHtml`, no `[innerHTML]` binding on API text. The API's half of that contract is proved in
   `XssTests`; the rendering half is a review gate on the front-end pull request.

## What the suite does not cover

Payments and card data (no provider in the test environment), outbound email delivery beyond the file provider,
and the cloud browser flows. Those are checked by hand before a release.
