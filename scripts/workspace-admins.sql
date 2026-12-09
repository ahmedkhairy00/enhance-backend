-- Who is the Admin of each workspace, and which workspaces have more than one.
--
-- A workspace is meant to have exactly one Admin, its owner, and that rule is enforced in the API
-- (Features/Tenancy/WorkspaceOwner.cs) rather than by a database constraint, because a workspace that already
-- had two would fail the constraint on deploy. This finds them. Section A only reads.
--
-- Run section A first. Section B changes rows and is commented out: which person keeps the role is a decision,
-- not something a script should make.

/* ============================== A. READ ONLY ============================== */

-- A1. Every workspace and its Admin, by name. A workspace with no Admin shows NULL: that one has nobody who can
--     reach the permission screen, and only the platform console can put somebody back.
SELECT t.Id AS WorkspaceId, t.Slug, t.Name, t.IsActive, u.Id AS AdminId, u.Email AS AdminEmail,
       u.FullName AS AdminName, u.IsActive AS AdminActive
FROM Tenants t
LEFT JOIN (
    SELECT ur.UserId, u2.TenantId
    FROM AspNetUserRoles ur
    JOIN AspNetRoles r ON r.Id = ur.RoleId
    JOIN AspNetUsers u2 ON u2.Id = ur.UserId
    WHERE r.Name = 'Admin' AND u2.DeletedAt IS NULL
) a ON a.TenantId = t.Id
LEFT JOIN AspNetUsers u ON u.Id = a.UserId
ORDER BY t.Slug;

-- A2. The workspaces with more than one Admin. Expected: no rows.
SELECT t.Slug, t.Name, COUNT(*) AS Admins
FROM Tenants t
JOIN AspNetUsers u ON u.TenantId = t.Id AND u.DeletedAt IS NULL
JOIN AspNetUserRoles ur ON ur.UserId = u.Id
JOIN AspNetRoles r ON r.Id = ur.RoleId
WHERE r.Name = 'Admin'
GROUP BY t.Slug, t.Name
HAVING COUNT(*) > 1
ORDER BY t.Slug;

-- A3. The workspaces with no Admin at all. Expected: no rows.
SELECT t.Slug, t.Name, t.CreatedAt
FROM Tenants t
WHERE NOT EXISTS (
    SELECT 1
    FROM AspNetUsers u
    JOIN AspNetUserRoles ur ON ur.UserId = u.Id
    JOIN AspNetRoles r ON r.Id = ur.RoleId
    WHERE u.TenantId = t.Id AND u.DeletedAt IS NULL AND r.Name = 'Admin')
ORDER BY t.CreatedAt;

/* ============================== B. REPAIR ============================== */

-- For a workspace A2 reported: keep one person as Admin and move the rest to Manager. Choose the survivor by
-- putting their email in @Keep. Run inside a transaction and read the counts before you commit.
--
-- DECLARE @Slug nvarchar(120) = N'the-workspace-slug';
-- DECLARE @Keep nvarchar(256) = N'the.person@example.com';
--
-- BEGIN TRANSACTION;
--
-- DECLARE @TenantId uniqueidentifier = (SELECT Id FROM Tenants WHERE Slug = @Slug);
-- DECLARE @AdminRole uniqueidentifier = (SELECT Id FROM AspNetRoles WHERE Name = 'Admin');
-- DECLARE @ManagerRole uniqueidentifier = (SELECT Id FROM AspNetRoles WHERE Name = 'Manager');
--
-- UPDATE ur
-- SET ur.RoleId = @ManagerRole
-- FROM AspNetUserRoles ur
-- JOIN AspNetUsers u ON u.Id = ur.UserId
-- WHERE u.TenantId = @TenantId AND ur.RoleId = @AdminRole
--   AND u.Email <> @Keep;
--
-- -- Read this before committing: exactly one Admin in that workspace, and it is the person you chose.
-- SELECT u.Email, r.Name
-- FROM AspNetUsers u
-- JOIN AspNetUserRoles ur ON ur.UserId = u.Id
-- JOIN AspNetRoles r ON r.Id = ur.RoleId
-- WHERE u.TenantId = @TenantId AND u.DeletedAt IS NULL
-- ORDER BY r.Name, u.Email;
--
-- COMMIT TRANSACTION;   -- or ROLLBACK TRANSACTION;

-- A workspace A3 reported has no Admin: the platform console fixes it with
-- PUT /api/platform/workspaces/{id}/admin { "userId": "...", "previousRole": "Manager" }, which names the person
-- who becomes the Admin. Nothing else in the product can create one, by design.
