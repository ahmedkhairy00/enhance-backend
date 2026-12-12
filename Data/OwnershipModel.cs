using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Data;

/// <summary>
/// The owner side of the model, kept in one file so the tenant side of <see cref="AppDbContext"/> stays readable and
/// the two isolation rules can be compared side by side.
///
/// The tenant filters are written in <see cref="AppDbContext.OnModelCreating"/> and they fail open: an empty tenant
/// widens a table to every workspace. The owner filters are written here and they fail closed: an empty owner answers
/// nothing. That is not a style choice. The public site is read with no principal at all, so a filter that widened on
/// an empty owner would publish every owner's asking price and every private discount to anybody who loaded a page.
/// </summary>
public static class OwnershipModel
{
    public static void ConfigureOwnership(this ModelBuilder b)
    {
        b.Entity<OwnerAccount>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(160).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.NationalId).HasMaxLength(40);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.VerificationNote).HasMaxLength(500);
            e.Property(x => x.PasswordHash).HasMaxLength(500);
            e.Property(x => x.DeletedReason).HasMaxLength(300);
            // One account per address, among the living. A deleted account frees its address for the person who
            // deleted it to register again, which is the only reason the filter is here.
            e.HasIndex(x => x.Email).IsUnique().HasFilter("DeletedAt IS NULL");
            e.HasIndex(x => new { x.Status, x.IsActive });
            e.HasMany(x => x.Units).WithOne(x => x.OwnerAccount).HasForeignKey(x => x.OwnerAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OwnerPasswordResetToken>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Language).HasMaxLength(8);
            // One live token per hash, and the lookup is by hash: the raw token is never stored.
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.OwnerAccountId, x.CreatedAt });
            e.HasOne<OwnerAccount>().WithMany().HasForeignKey(x => x.OwnerAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OwnerDocument>(e =>
        {
            e.Property(x => x.StorageKey).HasMaxLength(400).IsRequired();
            e.Property(x => x.OriginalFileName).HasMaxLength(300);
            e.Property(x => x.ContentType).HasMaxLength(120);
            e.Property(x => x.Reference).HasMaxLength(120);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ReviewNote).HasMaxLength(500);
            e.HasIndex(x => new { x.OwnerAccountId, x.Kind });
            e.HasOne(x => x.OwnerAccount).WithMany().HasForeignKey(x => x.OwnerAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OwnerUnit>(e =>
        {
            e.Property(x => x.ProjectName).HasMaxLength(200);
            e.Property(x => x.Building).HasMaxLength(120);
            e.Property(x => x.UnitNumber).HasMaxLength(60);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.City).HasMaxLength(120);
            e.Property(x => x.District).HasMaxLength(120);
            e.Property(x => x.DedupKey).HasMaxLength(400).IsRequired();
            e.Property(x => x.IdentitySource).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.AskingPrice).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.Property(x => x.DeletedReason).HasMaxLength(300);
            // The whole point of the unit: one row per flat. Two owners cannot register the same one, and a company
            // cannot register it at all. The filter lets a soft-deleted unit release its key, so a flat whose owner
            // left and came back is not permanently blocked.
            e.HasIndex(x => x.DedupKey).IsUnique().HasFilter("DeletedAt IS NULL");
            e.HasIndex(x => new { x.OwnerAccountId, x.Status });
            e.HasIndex(x => x.City);
        });

        b.Entity<UnitPriceEvent>(e =>
        {
            e.Property(x => x.Price).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.UnitId, x.RecordedAt });
            e.HasOne<OwnerUnit>().WithMany(x => x.PriceEvents).HasForeignKey(x => x.UnitId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UnitPriceChangeRequest>(e =>
        {
            e.Property(x => x.ProposedPrice).HasPrecision(18, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.HasIndex(x => new { x.UnitId, x.Status });
            e.HasIndex(x => new { x.RequestedByTenantId, x.Status });
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.RequestedByTenantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<UnitDiscountOffer>(e =>
        {
            e.Property(x => x.Percentage).HasPrecision(5, 2);
            e.Property(x => x.ReferencePrice).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => new { x.UnitId, x.Status, x.ExpiresAt });
            e.HasIndex(x => new { x.UnitEnquiryId, x.Status });
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
            // An offer without a buyer cannot exist: the enquiry is a real foreign key, not a note in a nullable column.
            e.HasOne<UnitEnquiry>().WithMany().HasForeignKey(x => x.UnitEnquiryId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<UnitPhoto>(e =>
        {
            e.Property(x => x.StorageKey).HasMaxLength(400).IsRequired();
            e.Property(x => x.OriginalFileName).HasMaxLength(300);
            e.Property(x => x.ContentType).HasMaxLength(120);
            e.Property(x => x.Lqip).HasMaxLength(4000);
            e.HasIndex(x => new { x.UnitId, x.SortOrder });
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UnitAppointment>(e =>
        {
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.CommissionPercent).HasPrecision(5, 2);
            e.Property(x => x.LeadSplitPercent).HasPrecision(5, 2);
            e.HasIndex(x => new { x.UnitId, x.Status });
            e.HasIndex(x => new { x.CompanyTenantId, x.Status });
            e.HasIndex(x => x.EndDate);
            // One live exclusive appointment per unit, held by the database and not only by the service. A shared
            // appointment is not constrained here; the cap on how many companies may hold one is a setting, and the
            // service counts live appointments to enforce it.
            e.HasIndex(x => x.UnitId).IsUnique().HasFilter("Mode = 'Exclusive' AND Status = 'Active'");
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.CompanyTenantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.BrokerUserId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AppointmentDecision>(e =>
        {
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Actor).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(400);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.AppointmentId, x.DecidedAt });
            e.HasOne(x => x.Appointment).WithMany().HasForeignKey(x => x.AppointmentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UnitEnquiry>(e =>
        {
            e.Property(x => x.BuyerName).HasMaxLength(160).IsRequired();
            e.Property(x => x.BuyerPhone).HasMaxLength(40);
            e.Property(x => x.BuyerEmail).HasMaxLength(320);
            e.Property(x => x.BuyerKey).HasMaxLength(320).IsRequired();
            e.HasIndex(x => new { x.UnitId, x.BuyerKey }).HasDatabaseName("IX_UnitEnquiries_UnitId_BuyerKey");
            // Exactly one first enquiry per buyer per unit, held by the database. A second company's enquiry is still
            // recorded (it happened, and it is what the split is calculated from), it is just not the one that owns
            // the lead.
            e.HasIndex(x => new { x.UnitId, x.BuyerKey }).IsUnique().HasFilter("IsFirstForBuyer = 1")
                .HasDatabaseName("IX_UnitEnquiries_UnitId_BuyerKey_First");
            e.HasIndex(x => new { x.CompanyTenantId, x.RegisteredAt });
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UnitAppointment>().WithMany().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.SetNull);
        });
    }

    /// <summary>
    /// The filters. Read them next to the tenant filters in <see cref="AppDbContext"/>: those say "this workspace, or
    /// everything when nobody said which", these say "this owner, or nothing".
    /// </summary>
    public static void ConfigureOwnershipFilters(this ModelBuilder b, AppDbContext context)
    {
        // Owner-only rows. A company never reads these tables directly; when it needs a unit it holds an appointment
        // to, it asks UnitRegister, which is the one place that lifts this filter and the only place that must.
        b.Entity<OwnerAccount>().HasQueryFilter(x =>
            x.DeletedAt == null && context.CurrentOwnerAccountId != Guid.Empty && x.Id == context.CurrentOwnerAccountId);
        b.Entity<OwnerDocument>().HasQueryFilter(x =>
            context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId);
        b.Entity<OwnerUnit>().HasQueryFilter(x =>
            x.DeletedAt == null && context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId);
        b.Entity<UnitPriceEvent>().HasQueryFilter(x =>
            context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId);
        b.Entity<UnitDiscountOffer>().HasQueryFilter(x =>
            context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId);
        b.Entity<UnitPhoto>().HasQueryFilter(x =>
            context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId);

        // Rows that belong to both sides of an appointment. One filter, two clauses, and neither clause can be true
        // when its context is empty: an owner sees every appointment on his own units, a company sees its own
        // appointments, and nobody sees anything else.
        b.Entity<UnitAppointment>().HasQueryFilter(x =>
            (context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId) ||
            (context.CurrentTenantId != Guid.Empty && x.CompanyTenantId == context.CurrentTenantId));
        b.Entity<AppointmentDecision>().HasQueryFilter(x =>
            (context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId) ||
            (context.CurrentTenantId != Guid.Empty && x.CompanyTenantId == context.CurrentTenantId));
        b.Entity<UnitEnquiry>().HasQueryFilter(x =>
            (context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId) ||
            (context.CurrentTenantId != Guid.Empty && x.CompanyTenantId == context.CurrentTenantId));
        b.Entity<UnitPriceChangeRequest>().HasQueryFilter(x =>
            (context.CurrentOwnerAccountId != Guid.Empty && x.OwnerAccountId == context.CurrentOwnerAccountId) ||
            (context.CurrentTenantId != Guid.Empty && x.RequestedByTenantId == context.CurrentTenantId));
    }
}
