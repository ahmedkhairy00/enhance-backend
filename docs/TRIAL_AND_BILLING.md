# The trial and the subscription

A new workspace starts on a trial, not on a paid plan and not on a card.

| Rule | Where it lives |
| --- | --- |
| 14 days | `Billing:TrialDays` in `appsettings.json` |
| Growth plan | `Billing:TrialPlanCode` (falls back to the first active plan) |
| No card up front | the subscription is created with `Amount = 0` and no external reference; nothing is charged during the trial |
| The data stays | nothing is deleted when the trial ends. `EntitlementService` reports the workspace as read-only, and the same rows are there the moment the subscription becomes active |

## Signing up

`POST /api/auth/signup` with `{ companyName, fullName, email, password }` creates: the workspace (slug derived from
the company name, made unique), the subscription on the trial plan with `TrialEndsAt = now + 14 days`, and the
first user, who gets the Admin role. It answers 201 with the slug, the plan, `trialing` and the exact `trialEndsAt`.

Errors: a duplicate email anywhere on the platform is a field error on `email` (checked across tenants, not only
the current one), and a password shorter than eight characters is a field error on `password`.

The caller then signs in with the usual `POST /api/auth/login` and sends `X-Tenant: <slug>` on every request, the
same way the seeded workspace works.

## What the trial looks like from the inside

`GET /api/billing/subscription` returns `status: Trialing`, the plan, `amount: 0`, `trialEndsAt`, the limits from
the plan, and `isReadOnly`. `isReadOnly` becomes true when the trial has run out, which every write endpoint
already honours through `EntitlementService`; the records themselves are untouched.

Subscribing is `PUT /api/admin/billing/subscription` with `{ planCode, status: "Active" }`, which sets the period
and the amount from the plan and lifts the read-only state. Nothing has to be migrated, because the trial data is
the workspace data.

## Verified

Against a fresh database on 2026-12-08:

| Call | Expected | Actual |
| --- | --- | --- |
| `POST /api/auth/signup` for Nile Estates | 201, growth, trialing, 14 days | 201 `{"tenantSlug":"nile-estates","planCode":"growth","status":"trialing","trialEndsAt":"2026-12-22T09:08:46Z","trialDays":14}` |
| login on the new tenant | token | token, 687 chars |
| `GET /api/billing/subscription` | Growth, Trialing, amount 0, not read-only | `{"planCode":"growth","status":"Trialing","amount":0,"isReadOnly":false}` |
| signup again with the same email | 400 on `email` | 400 `{"email":["That email already has an account."]}` |
| signup with a five character password | 400 on `password` | 400 `{"password":["password must be at least 8 characters."]}` |

## Still open

The signup screen exists (the front's `src/app/pages/signup`) and the API and the rule above are in place and
proven. What is not built is the trial banner in the admin: nothing yet tells the owner how many days are left, or
offers the upgrade before the trial turns the workspace read-only.
