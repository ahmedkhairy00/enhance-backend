# Demo identities in a database that already has them

Turning the demo seed off stops new demo workspaces. It does nothing about the ones a database already carries, and
those accounts still work with the passwords this README used to print. This is the check for that, and the way to
close it, on a live database, without deleting anything.

`scripts/demo-identities.sql` holds both halves. Section A only reads. Section B changes rows, inside a transaction
you commit or roll back yourself.

## How a demo row is recognised

Every demo workspace's slug starts with `demo-` (`DemoTenantSeed.SlugPrefix` in `Data/DemoTenantSeed.cs`), and every
row the demo seed writes carries its workspace's key. So one predicate finds the workspaces, and their key finds
their accounts, properties, projects, enquiries and pages.

That marker is only trustworthy if nothing else can land on it. A real company called "Demo Builders" would have
slugified to `demo-builders`, which is why signup and bulk workspace creation now move any slug starting with
`demo-` to `ws-demo-...`. The suite proves it (`DemoIdentitiesTests`). The four seeded workspaces are
`demo-nile-crest`, `demo-oasis-gate`, `demo-marina-pearl` and `demo-falcon-dunes`, and their accounts use addresses
on `@demo-<slug>.example`.

## What he runs

Open `scripts/demo-identities.sql` in SSMS, Azure Data Studio, the hosting panel's query window, or `sqlcmd`
against the production database. Run section A first.

What to expect:

- **A1** lists the demo workspaces: four rows, the names Nile Crest Real Estate, Oasis Gate Real Estate, Marina
  Pearl Properties, Falcon Dunes Real Estate, with the `CreatedAt` of whenever that database was first seeded.
- **A2** lists every account the demo seed created: workspace, email, name, `IsActive`, `DeletedAt`, `CreatedAt`.
  This is the list that matters. Each row that still shows `IsActive = 1` and no `DeletedAt` can sign in today with
  the old README password.
- **A3** shows their roles (Admin, Manager, Sales, Editor per workspace).
- **A4** counts what each workspace holds. Informational only.
- **A5** and **A6** are cross-checks and should return nothing: an account on a demo address living outside a demo
  workspace, and a workspace on the demo prefix that the seed did not create.

If A1 returns nothing, that database has no demo workspaces and there is nothing to do. That is a real answer, not a
failed check.

## What neutralising does

Section B, inside `BEGIN TRANSACTION`, for every account in a demo workspace:

- `IsActive = 0`. This is the switch the product itself uses: the API refuses a disabled account at sign-in with 403
  "This account is disabled."
- `PasswordHash = NULL`, so the old fixed password cannot be used again and the account would need a real password
  reset before it could ever work again. The suite proves that too (`An_account_whose_password_hash_was_removed_cannot_sign_in`).
- `SecurityStamp` replaced, `LockoutEnd` set far out. Belt and braces for any future code path that checks them.

It then prints the row count, and the per-workspace count of accounts still enabled, which should be 0 everywhere
before the commit. Then it waits for `COMMIT TRANSACTION` or `ROLLBACK TRANSACTION`.

What it does not do: it deletes nothing, and it does not touch properties, projects, enquiries, pages, media,
settings or any other workspace data. The demo workspaces stay listed in the platform console. If he also wants
their public sites to stop answering, the script has one commented statement for that: `UPDATE Tenants SET IsActive
= 0 WHERE Slug LIKE 'demo-%'`. That hides them, deletes nothing, and is his call.

## Two things to know before running it

- **Sign-ins stop immediately; tokens already issued do not.** The API validates a signed token without looking the
  account up again, and there is no revocation list. Production tokens live 240 minutes (`Jwt:ExpiryMinutes`), so a
  demo token minted just before the update keeps working for up to four hours. Cutting that off at once means
  rotating `Jwt:Key`, which signs out every real user as well. Worth knowing, not worth doing silently.
- **SQLite.** If that environment runs SQLite instead of SQL Server, two bits change: `CONVERT(nvarchar(64),
  NEWID())` becomes `lower(hex(randomblob(16)))`, and the `LockoutEnd` literal becomes a plain text timestamp. The
  selects are the same.

## If he would rather not run SQL

The same answer comes from the platform console: `GET /api/platform/workspaces` lists every workspace with its
slug, and `GET /api/admin/users` in that workspace lists its accounts with `isActive`. It is slower and it needs a
signed-in operator session, but it needs no database access. The SQL is there because it answers the whole question
in one pass and cannot miss a workspace.
