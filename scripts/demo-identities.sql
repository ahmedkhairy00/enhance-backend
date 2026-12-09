-- Demo identities in a deployed database.
--
-- The demo seed is off by default and Production refuses it, but a database seeded before that change still has
-- the demo workspaces and their accounts, and those accounts still work with the passwords the README used to
-- print. This script answers that in two halves: section A only reads, section B neutralises.
--
-- How a demo row is recognised: every demo workspace's slug starts with "demo-" (DemoTenantSeed.SlugPrefix in
-- Data/DemoTenantSeed.cs), and every row the demo seed writes carries its workspace's key. Since the change that
-- came with this script, signup and bulk creation move a real company called "Demo ..." to a "ws-demo-..." slug,
-- so "demo-" now means demo seed and nothing else.
--
-- Run section A first. Nothing in it writes.
-- Section B changes rows: read it, run it inside the transaction, look at the numbers, then COMMIT or ROLLBACK.

/* ============================== A. READ ONLY ============================== */

-- A1. The demo workspaces.
SELECT t.Id, t.Slug, t.Name, t.Plan, t.IsActive, t.CreatedAt
FROM Tenants t
WHERE t.Slug LIKE 'demo-%'
ORDER BY t.Slug;

-- A2. Every account the demo seed created, with when it was created and whether it can still sign in.
--     IsActive is what the API checks at sign-in; DeletedAt is the soft delete, so a non-null value means the
--     account is already hidden and cannot sign in either.
SELECT t.Slug AS Workspace, u.Id AS UserId, u.Email, u.FullName, u.IsActive, u.DeletedAt, u.CreatedAt
FROM AspNetUsers u
JOIN Tenants t ON t.Id = u.TenantId
WHERE t.Slug LIKE 'demo-%'
ORDER BY t.Slug, u.Email;

-- A3. The roles those accounts hold.
SELECT t.Slug AS Workspace, u.Email, r.Name AS Role
FROM AspNetUsers u
JOIN Tenants t ON t.Id = u.TenantId
JOIN AspNetUserRoles ur ON ur.UserId = u.Id
JOIN AspNetRoles r ON r.Id = ur.RoleId
WHERE t.Slug LIKE 'demo-%'
ORDER BY t.Slug, u.Email;

-- A4. What each demo workspace holds. Informational: section B leaves all of this in place.
SELECT t.Slug,
       (SELECT COUNT(*) FROM Properties p WHERE p.TenantId = t.Id) AS Properties,
       (SELECT COUNT(*) FROM Projects p WHERE p.TenantId = t.Id) AS Projects,
       (SELECT COUNT(*) FROM Leads l WHERE l.TenantId = t.Id) AS Leads,
       (SELECT COUNT(*) FROM AspNetUsers u WHERE u.TenantId = t.Id) AS Accounts
FROM Tenants t
WHERE t.Slug LIKE 'demo-%'
ORDER BY t.Slug;

-- A5. A cross-check: an account on a demo address that does not sit in a demo workspace. Expected: no rows.
SELECT u.Email, t.Slug AS Workspace, u.IsActive, u.CreatedAt
FROM AspNetUsers u
JOIN Tenants t ON t.Id = u.TenantId
WHERE u.Email LIKE '%@demo-%.example'
  AND t.Slug NOT LIKE 'demo-%';

-- A6. A cross-check the other way: a workspace whose slug starts with demo- that the seed did not make.
--     Expected: no rows. (Name and the subscription row are the give-away if this ever returns something.)
SELECT t.Slug, t.Name, t.CreatedAt,
       (SELECT COUNT(*) FROM Subscriptions s WHERE s.TenantId = t.Id) AS Subscriptions
FROM Tenants t
WHERE t.Slug LIKE 'demo-%'
ORDER BY t.CreatedAt;

/* ============================== B. NEUTRALISE ============================== */

-- What this does: switches every demo account off and removes its password, so the fixed demo password cannot be
-- used again, and forces a real password reset before the account could ever be used again. What it does not do:
-- it deletes nothing, it does not touch properties, projects, enquiries, pages or any other workspace data, and it
-- leaves the demo workspaces themselves in place. Uncomment the last statement in the transaction if you also want
-- their public sites to stop answering; that is a separate decision and it hides the demo catalogue, not deletes it.
--
-- Sign-ins stop immediately. Tokens already issued keep working until they expire: the API validates a signed
-- token without looking the account up again, and Production tokens live 240 minutes (Jwt:ExpiryMinutes). If you
-- need those cut off at once, the only lever today is rotating Jwt:Key, which signs out every real user too.

BEGIN TRANSACTION;

UPDATE u
SET u.IsActive = 0,
    u.PasswordHash = NULL,
    u.SecurityStamp = CONVERT(nvarchar(64), NEWID()),
    u.LockoutEnabled = 1,
    u.LockoutEnd = '9999-12-31T00:00:00+00:00'
FROM AspNetUsers u
JOIN Tenants t ON t.Id = u.TenantId
WHERE t.Slug LIKE 'demo-%';

SELECT @@ROWCOUNT AS AccountsNeutralised;

-- Optional: switch the demo workspaces off as well, so their public sites stop answering. Data stays.
-- UPDATE Tenants SET IsActive = 0 WHERE Slug LIKE 'demo-%';

-- Read this before you commit: every demo workspace should show 0 here.
SELECT t.Slug, COUNT(*) AS StillEnabled
FROM AspNetUsers u
JOIN Tenants t ON t.Id = u.TenantId
WHERE t.Slug LIKE 'demo-%' AND u.IsActive = 1 AND u.DeletedAt IS NULL
GROUP BY t.Slug;

-- Then either:
-- COMMIT TRANSACTION;
-- or:
-- ROLLBACK TRANSACTION;
