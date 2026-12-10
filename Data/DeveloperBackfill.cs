using Enhance.Api.Common;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// Turns the developer names projects already carry into developer records, once. Before this, "Palm Hills",
/// "palm hills" and "Palm Hills " were three different answers to the same question, so a developer filter could
/// never be trusted and a developer page could not exist. Every distinct name, compared without case or padding,
/// becomes one row, and every project that typed it points at that row.
///
/// Idempotent: a project that already has a developer record is left alone, so a second start changes nothing. The
/// text column is kept as it is, because a name someone typed is not the application's to rewrite.
/// </summary>
public static class DeveloperBackfill
{
    public static async Task ApplyAsync(AppDbContext db, ILogger logger, CancellationToken ct = default)
    {
        // Ignore the soft-delete filter on purpose: a deleted project still names a developer, and a record that
        // exists is cheaper than one created twice.
        var projects = await db.Projects.IgnoreQueryFilters()
            .Where(p => p.DeveloperId == null && p.Developer != null && p.Developer != "")
            .Select(p => new { p.Id, p.TenantId, p.Developer })
            .ToListAsync(ct);
        if (projects.Count == 0) return;

        var existing = await db.Developers.IgnoreQueryFilters().ToListAsync(ct);
        var created = 0;
        var linked = 0;

        foreach (var group in projects.GroupBy(p => new
                 {
                     p.TenantId,
                     Name = (p.Developer ?? string.Empty).Trim().ToLowerInvariant()
                 }).Where(g => g.Key.Name.Length > 0))
        {
            var name = group.First().Developer!.Trim();
            var record = existing.FirstOrDefault(d => d.TenantId == group.Key.TenantId &&
                                                      string.Equals(d.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (record is null)
            {
                record = new Developer
                {
                    TenantId = group.Key.TenantId,
                    Name = name,
                    Slug = await Slugger.UniqueAsync(Slugger.Create(name, "developer"),
                        async candidate => await db.Developers.IgnoreQueryFilters()
                            .AnyAsync(d => d.TenantId == group.Key.TenantId && d.Slug == candidate, ct))
                };
                db.Developers.Add(record);
                existing.Add(record);
                created++;
            }

            var ids = group.Select(p => p.Id).ToList();
            var rows = await db.Projects.IgnoreQueryFilters().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
            foreach (var project in rows)
            {
                project.DeveloperId = record.Id;
                linked++;
            }
        }

        if (created == 0 && linked == 0) return;

        await db.SaveChangesAsync(ct);
        logger.LogWarning(
            "Developer records: {Created} created and {Linked} project(s) linked from the names they carried. Every project with a developer name now has a record; a second start changes nothing.",
            created, linked);
    }
}
