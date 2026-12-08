namespace Enhance.Api.Domain;

/// <summary>
/// A record with commercial meaning is never destroyed by a delete action: it is marked here, and the global
/// query filter in <see cref="Data.AppDbContext"/> hides it from every ordinary query. The admin deleted-records
/// screen is the only place that reads marked rows back, and a restore is the only thing that clears the mark.
/// Housekeeping rows (upload sessions, campaign recipients, section items) keep hard deletes.
/// </summary>
public interface ISoftDeletable
{
    DateTimeOffset? DeletedAt { get; set; }
    Guid? DeletedByUserId { get; set; }
    string? DeletedReason { get; set; }
}

public static class SoftDelete
{
    /// <summary>The suffix that frees a slug for reuse while the record is still restorable.</summary>
    public const string SlugSuffix = "--deleted-";

    public static void MarkDeleted(this ISoftDeletable entity, Guid? byUserId, string? reason = null)
    {
        entity.DeletedAt = DateTimeOffset.UtcNow;
        entity.DeletedByUserId = byUserId;
        entity.DeletedReason = reason;
    }

    public static void Restore(this ISoftDeletable entity)
    {
        entity.DeletedAt = null;
        entity.DeletedByUserId = null;
        entity.DeletedReason = null;
    }

    public static string FreedSlug(string slug, Guid id) => slug + SlugSuffix + id.ToString("N")[..6];

    /// <summary>The slug a restored record should try to take back, or null when it was never freed.</summary>
    public static string? OriginalSlug(string slug)
    {
        var at = slug.IndexOf(SlugSuffix, StringComparison.Ordinal);
        return at > 0 ? slug[..at] : null;
    }
}
