using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Enhance.Api.Data;

public class AppDbContext : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>
{
    private readonly ITenantContext _tenant;
    private readonly IOwnerContext? _owner;

    public AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant, IOwnerContext? owner = null)
        : base(options)
    {
        _tenant = tenant;
        _owner = owner;
    }

    public Guid CurrentTenantId => _tenant.TenantId;

    /// <summary>
    /// The owner a request belongs to, or empty. Read by the owner-side query filters only, and those filters treat
    /// empty as "nothing" rather than as "everything": see <see cref="OwnershipModel.ConfigureOwnershipFilters"/>.
    /// </summary>
    public Guid CurrentOwnerAccountId => _owner?.OwnerAccountId ?? Guid.Empty;

    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<Project> Projects => Set<Project>();
    public DbSet<Developer> Developers => Set<Developer>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<PropertyFeature> PropertyFeatures => Set<PropertyFeature>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<MediaVariant> MediaVariants => Set<MediaVariant>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<LeadAssignment> LeadAssignments => Set<LeadAssignment>();
    public DbSet<Viewing> Viewings => Set<Viewing>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ContractTemplate> ContractTemplates => Set<ContractTemplate>();
    public DbSet<ContractDocument> ContractDocuments => Set<ContractDocument>();
    public DbSet<EmailCampaign> EmailCampaigns => Set<EmailCampaign>();
    public DbSet<EmailRecipient> EmailRecipients => Set<EmailRecipient>();
    public DbSet<EmailSuppression> EmailSuppressions => Set<EmailSuppression>();
    public DbSet<SitePage> SitePages => Set<SitePage>();
    public DbSet<SiteSection> SiteSections => Set<SiteSection>();
    public DbSet<SectionItem> SectionItems => Set<SectionItem>();
    public DbSet<SiteSetting> SiteSettings => Set<SiteSetting>();
    public DbSet<NavItem> NavItems => Set<NavItem>();
    public DbSet<Language> Languages => Set<Language>();
    public DbSet<Translation> Translations => Set<Translation>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<PlanFeature> PlanFeatures => Set<PlanFeature>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<ComponentPermission> ComponentPermissions => Set<ComponentPermission>();
    public DbSet<UploadSession> UploadSessions => Set<UploadSession>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    // The owner side of the market: the flat, the price it is offered at, the private discount, and the appointments
    // that let a company advertise it. None of these carries a TenantId; see Domain/Ownership.cs.
    public DbSet<OwnerAccount> OwnerAccounts => Set<OwnerAccount>();
    public DbSet<OwnerDocument> OwnerDocuments => Set<OwnerDocument>();
    public DbSet<OwnerUnit> OwnerUnits => Set<OwnerUnit>();
    public DbSet<UnitPriceEvent> UnitPriceEvents => Set<UnitPriceEvent>();
    public DbSet<UnitPriceChangeRequest> UnitPriceChangeRequests => Set<UnitPriceChangeRequest>();
    public DbSet<UnitDiscountOffer> UnitDiscountOffers => Set<UnitDiscountOffer>();
    public DbSet<UnitPhoto> UnitPhotos => Set<UnitPhoto>();
    public DbSet<UnitAppointment> UnitAppointments => Set<UnitAppointment>();
    public DbSet<AppointmentDecision> AppointmentDecisions => Set<AppointmentDecision>();
    public DbSet<UnitEnquiry> UnitEnquiries => Set<UnitEnquiry>();
    public DbSet<OwnerPasswordResetToken> OwnerPasswordResetTokens => Set<OwnerPasswordResetToken>();

    public override int SaveChanges()
    {
        ApplyTenantStamp();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplyTenantStamp();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void ApplyTenantStamp()
    {
        if (CurrentTenantId == Guid.Empty) return;
        foreach (var entry in ChangeTracker.Entries<ITenantEntity>())
        {
            if (entry.State == EntityState.Added && entry.Entity.TenantId == Guid.Empty)
                entry.Entity.TenantId = CurrentTenantId;
        }
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Tenant>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.PrimaryDomain).HasMaxLength(200);
            e.Property(x => x.LogoUrl).HasMaxLength(600);
            e.Property(x => x.PublicPhone).HasMaxLength(40);
            e.Property(x => x.PublicEmail).HasMaxLength(200);
            e.Property(x => x.PublicAddress).HasMaxLength(300);
            e.Property(x => x.ConnectionString).HasMaxLength(1000);
            e.Property(x => x.Plan).HasMaxLength(40);
            // The licence a company must hold before an owner may appoint it. Null on every workspace that existed
            // before this column, which is why the appointment rule reads it and the publish rule does not.
            e.Property(x => x.LicenceNumber).HasMaxLength(80);
            e.Property(x => x.LicenceAuthority).HasMaxLength(160);
            e.Property(x => x.LicenceVerifiedNote).HasMaxLength(500);
        });

        b.Entity<AppUser>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(160);
            e.Property(x => x.JobTitle).HasMaxLength(120);
        });

        b.Entity<Team>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            // One name per workspace among the teams that still exist: a deleted team's name is free again, which is what
            // the screen promises when it says a removed team can be made again. A unique index without that filter turns
            // a legitimate name into a failure nothing on the screen can explain, so the filter is part of the rule.
            var sqliteProvider = Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
            var teamName = e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
            teamName.HasFilter(sqliteProvider ? "\"DeletedAt\" IS NULL" : "[DeletedAt] IS NULL");

            // A manager holds one team at a time, which the endpoint refuses in words; the index is the guarantee behind
            // it. Both halves have to ignore deleted teams: a removed team must not keep its manager out of the next one,
            // which is exactly what an index without this filter did.
            var teamManager = e.HasIndex(x => new { x.TenantId, x.ManagerUserId }).IsUnique();
            teamManager.HasFilter(sqliteProvider
                ? "\"ManagerUserId\" IS NOT NULL AND \"DeletedAt\" IS NULL"
                : "[ManagerUserId] IS NOT NULL AND [DeletedAt] IS NULL");
            e.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerUserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Developer>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(160).IsRequired();
            // The same rule as a team's name: a deleted developer's slug is free again, so the index only covers live rows.
            var developerSlug = e.HasIndex(x => new { x.TenantId, x.Slug }).IsUnique();
            developerSlug.HasFilter(Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true
                ? "\"DeletedAt\" IS NULL"
                : "[DeletedAt] IS NULL");
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.Website).HasMaxLength(300);
            e.Property(x => x.LogoUrl).HasMaxLength(600);
        });

        b.Entity<Project>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(160).IsRequired();
            // Slugs are unique inside a workspace, not across the platform: two companies may both have a
            // project called the-grove, and each serves it at its own address.
            e.HasIndex(x => new { x.TenantId, x.Slug }).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.City).HasMaxLength(120);
            e.Property(x => x.District).HasMaxLength(120);
            e.Property(x => x.Developer).HasMaxLength(160);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            // The developer as a record. SetNull rather than cascade: removing a company must never take its projects
            // with it, and the free-text column above still holds the name for anyone reading it.
            e.HasOne(x => x.DeveloperCompany).WithMany(x => x.Projects).HasForeignKey(x => x.DeveloperId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.TenantId, x.DeveloperId });
            e.HasMany(x => x.Media).WithOne(x => x.Project).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Property>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(180).IsRequired();
            e.HasIndex(x => new { x.TenantId, x.Slug }).IsUnique();
            e.Property(x => x.Title).HasMaxLength(240).IsRequired();
            e.Property(x => x.Description).HasMaxLength(8000);
            e.Property(x => x.Price).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.Property(x => x.City).HasMaxLength(120);
            e.Property(x => x.District).HasMaxLength(120);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            // The unit category: one of PropertyCategories, or null on a unit that predates it.
            e.Property(x => x.Category).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.Category });
            e.HasIndex(x => new { x.Status, x.IsPublished });
            e.HasIndex(x => x.City);
            // The unit this listing advertises, when it advertises one. Null means a listing the company wrote about a
            // flat it did not take from an owner, which is every listing that existed before appointments; those keep
            // their own price and behave exactly as they did. A linked listing's price is a projection of the owner's
            // asking price and no company endpoint may write it.
            //
            // There is deliberately no navigation property to OwnerUnit. The unit is filtered to its owner, so a company
            // context would silently read null through an Include; every company read of a unit goes through
            // UnitRegister, which checks the appointment first. A navigation here would invite the shortcut.
            e.HasIndex(x => x.UnitId);
            e.HasOne<OwnerUnit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Project).WithMany(x => x.Properties).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Agent).WithMany(x => x.Properties).HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Features).WithOne(x => x.Property).HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Media).WithOne(x => x.Property).HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PropertyFeature>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.PropertyId, x.SortOrder });
        });

        b.Entity<MediaAsset>(e =>
        {
            e.Property(x => x.StorageKey).HasMaxLength(400).IsRequired();
            e.Property(x => x.OriginalFileName).HasMaxLength(300);
            e.Property(x => x.ContentType).HasMaxLength(120);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Lqip).HasMaxLength(4000);
            e.Property(x => x.PosterKey).HasMaxLength(400);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.PropertyId, x.SortOrder });
            e.HasIndex(x => new { x.ProjectId, x.SortOrder });
            e.HasMany(x => x.Variants).WithOne(x => x.MediaAsset).HasForeignKey(x => x.MediaAssetId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MediaVariant>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(32).IsRequired();
            e.Property(x => x.StorageKey).HasMaxLength(400).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(120);
            e.HasIndex(x => new { x.MediaAssetId, x.Label }).IsUnique();
        });

        b.Entity<Lead>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Message).HasMaxLength(4000);
            e.Property(x => x.Source).HasMaxLength(120);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => x.Email);
            e.HasIndex(x => x.CreatedAt);
            e.HasOne(x => x.Property).WithMany(x => x.Leads).HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.RoutingReason).HasMaxLength(200);
            e.Property(x => x.NextStep).HasMaxLength(300);
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.NextStepDueAt);
        });

        // How an enquiry got to the desk it is on. Read newest-first per enquiry, so the index leads with the lead.
        b.Entity<LeadAssignment>(e =>
        {
            e.Property(x => x.ByUserName).HasMaxLength(160);
            e.Property(x => x.FromOwnerName).HasMaxLength(160);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.HasIndex(x => new { x.LeadId, x.At });
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Viewing>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.StatusReason).HasMaxLength(300);
            e.HasIndex(x => x.StartsAt);
            // One advisor cannot be in two places at once. The endpoint's check before the write is a courtesy
            // that gives a good message; this index is what holds when two requests arrive together. A cancelled
            // appointment releases the slot, and an appointment with no advisor yet is not an advisor's time, so
            // neither of those is covered.
            e.HasIndex(x => new { x.TenantId, x.OwnerId, x.StartsAt })
                .IsUnique()
                .HasFilter("[OwnerId] IS NOT NULL AND [Status] <> 'Cancelled'")
                .HasDatabaseName("IX_Viewings_Owner_Slot");
            e.HasIndex(x => new { x.OwnerId, x.StartsAt });
            e.HasIndex(x => new { x.PropertyId, x.StartsAt });
            e.HasOne(x => x.Property).WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Contract>(e =>
        {
            e.Property(x => x.ReferenceNumber).HasMaxLength(40).IsRequired();
            // Unique inside the workspace and only among live rows: a deleted contract still holds its number in
            // the table, so the index is filtered, and the API refuses to reuse a number a deleted row used.
            e.HasIndex(x => new { x.TenantId, x.ReferenceNumber }).IsUnique().HasFilter("DeletedAt IS NULL");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Currency).HasMaxLength(8);
            e.Property(x => x.TotalAmount).HasPrecision(18, 2);
            e.Property(x => x.DepositAmount).HasPrecision(18, 2);
            e.Property(x => x.InstallmentAmount).HasPrecision(18, 2);
            e.Property(x => x.SellerName).HasMaxLength(200).IsRequired();
            e.Property(x => x.SellerIdentifier).HasMaxLength(120);
            e.Property(x => x.SellerAddress).HasMaxLength(300);
            e.Property(x => x.SellerRepresentative).HasMaxLength(200);
            e.Property(x => x.BuyerName).HasMaxLength(200).IsRequired();
            e.Property(x => x.BuyerIdentifier).HasMaxLength(120);
            e.Property(x => x.BuyerAddress).HasMaxLength(300);
            e.Property(x => x.BuyerPhone).HasMaxLength(40);
            e.Property(x => x.PaymentTerms).HasMaxLength(2000);
            e.Property(x => x.DeletedReason).HasMaxLength(300);
            e.HasIndex(x => new { x.TenantId, x.Status });
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.IssueDate);
            e.HasOne(x => x.Property).WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Documents).WithOne(d => d.Contract).HasForeignKey(d => d.ContractId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ContractTemplate>(e =>
        {
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LanguageCode).HasMaxLength(8).IsRequired();
            e.Property(x => x.Body).HasMaxLength(40000);
            // One body per contract type per language per workspace: a rent contract prints the rent wording, and
            // the row a print reads is the row the admin last saved for that type.
            e.HasIndex(x => new { x.TenantId, x.Type, x.LanguageCode }).IsUnique();
        });

        b.Entity<ContractDocument>(e =>
        {
            e.Property(x => x.LanguageCode).HasMaxLength(8).IsRequired();
            e.Property(x => x.Direction).HasMaxLength(3).IsRequired();
            e.Property(x => x.Title).HasMaxLength(240);
            e.Property(x => x.Body).HasMaxLength(40000);
            // One frozen render per contract, language and version. This is what makes a reprint return the paper
            // somebody already holds instead of a fresh render of a template that has since changed.
            e.HasIndex(x => new { x.TenantId, x.ContractId, x.LanguageCode, x.ContractVersion }).IsUnique();
            e.HasIndex(x => x.ContractId);
        });

        b.Entity<EmailCampaign>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
            // The line an inbox shows beside the subject, and the composed body as blocks. A campaign written before
            // the composer existed has neither: its body is the raw HTML in HtmlBody.
            e.Property(x => x.Preheader).HasMaxLength(200);
            e.Property(x => x.BlocksJson).HasMaxLength(60000);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Audience).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.CustomRecipients).HasMaxLength(8000);
            // One role, when the campaign goes to a team rather than to everybody.
            e.Property(x => x.AudienceRole).HasMaxLength(40);
            e.HasOne(x => x.CreatedBy).WithMany(x => x.Campaigns).HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Recipients).WithOne(x => x.Campaign).HasForeignKey(x => x.CampaignId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EmailRecipient>(e =>
        {
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            e.Property(x => x.Name).HasMaxLength(160);
            e.Property(x => x.UnsubscribeToken).HasMaxLength(64).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasIndex(x => new { x.CampaignId, x.Status });
            e.HasIndex(x => x.UnsubscribeToken).IsUnique();
        });

        b.Entity<EmailSuppression>(e =>
        {
            e.Property(x => x.Email).HasMaxLength(320).IsRequired();
            // One address can opt out of one workspace's mail without opting out of another's.
            e.HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
        });

        b.Entity<SitePage>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.TenantId, x.Slug }).IsUnique();
            e.Property(x => x.Title).HasMaxLength(240);
            e.Property(x => x.MetaDescription).HasMaxLength(400);
            e.HasMany(x => x.Sections).WithOne(x => x.Page).HasForeignKey(x => x.PageId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SiteSection>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(80).IsRequired();
            e.HasIndex(x => new { x.PageId, x.Key }).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Eyebrow).HasMaxLength(120);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Subtitle).HasMaxLength(600);
            e.Property(x => x.Body).HasMaxLength(8000);
            e.Property(x => x.ImageUrl).HasMaxLength(600);
            e.Property(x => x.ActionLabel).HasMaxLength(120);
            e.Property(x => x.ActionUrl).HasMaxLength(400);
            e.HasMany(x => x.Items).WithOne(x => x.Section).HasForeignKey(x => x.SectionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SectionItem>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(240);
            e.Property(x => x.Body).HasMaxLength(2000);
            e.Property(x => x.Label).HasMaxLength(120);
            e.Property(x => x.Value).HasMaxLength(120);
            e.Property(x => x.Icon).HasMaxLength(60);
            e.Property(x => x.ImageUrl).HasMaxLength(600);
            e.Property(x => x.Url).HasMaxLength(400);
        });

        b.Entity<SiteSetting>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(120).IsRequired();
            // Every workspace keeps its own copy of brand.name, contact.email and the rest.
            e.HasIndex(x => new { x.TenantId, x.Key }).IsUnique();
            e.Property(x => x.Value).HasMaxLength(4000);
            e.Property(x => x.Group).HasMaxLength(60);
        });

        b.Entity<NavItem>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(120);
            e.Property(x => x.Url).HasMaxLength(400);
            e.Property(x => x.ParentKey).HasMaxLength(80);
        });

        b.Entity<Language>(e =>
        {
            e.HasKey(x => x.Code);
            e.Property(x => x.Code).HasMaxLength(8);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.NativeName).HasMaxLength(60);
        });

        b.Entity<Translation>(e =>
        {
            e.Property(x => x.LanguageCode).HasMaxLength(8).IsRequired();
            e.Property(x => x.Namespace).HasMaxLength(60).IsRequired();
            e.Property(x => x.EntityKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.Field).HasMaxLength(60).IsRequired();
            e.Property(x => x.Value).HasMaxLength(8000);
            e.HasIndex(x => new { x.TenantId, x.LanguageCode, x.Namespace, x.EntityKey, x.Field }).IsUnique();
            e.HasIndex(x => new { x.Namespace, x.EntityKey });
            e.HasOne(x => x.Language).WithMany().HasForeignKey(x => x.LanguageCode).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Plan>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(40).IsRequired();
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.PriceEgp).HasPrecision(12, 2);
            e.Property(x => x.PriceUsd).HasPrecision(12, 2);
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<PlanFeature>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(120).IsRequired();
            e.HasOne(x => x.Plan).WithMany(x => x.Features).HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Subscription>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(12, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.HasOne(x => x.Plan).WithMany(x => x.Subscriptions).HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.TenantId);
        });

        b.Entity<ComponentPermission>(e =>
        {
            e.Property(x => x.ComponentKey).HasMaxLength(80).IsRequired();
            e.Property(x => x.RoleName).HasMaxLength(40);
            e.HasIndex(x => new { x.ComponentKey, x.RoleName, x.UserId });
        });

        b.Entity<PasswordResetToken>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Language).HasMaxLength(8);
            e.Property(x => x.Phone).HasMaxLength(24);
            e.Property(x => x.CodeHash).HasMaxLength(64);
            // The link is looked up by its hash and nothing else, so that index is what every request reads.
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        b.Entity<UploadSession>(e =>
        {
            e.Property(x => x.FileName).HasMaxLength(300);
            e.Property(x => x.ContentType).HasMaxLength(120);
            e.Property(x => x.Checksum).HasMaxLength(64);
            e.HasIndex(x => new { x.Status, x.UpdatedAt });
        });

        // The owner side: its own tables, its own configuration and its own filters, in one file. Called before the
        // provider-specific conversion below so the new columns are converted with the rest.
        b.ConfigureOwnership();

        // Tenant isolation and soft delete: one filter per table, applied here and nowhere else. A marked row is
        // invisible to every query in the application; only IgnoreQueryFilters in the admin restore path sees it.
        //
        // The empty tenant widens a table to every workspace, and that is load-bearing: the seeder, the login handler
        // and the platform console all run with no workspace chosen. It was safe while every authenticated request
        // arrived with a workspace, because the only tenant-less callers were the platform's own startup code. The
        // owner is the first principal that is signed in and has no workspace at all, and for him the widening would
        // hand every company's listings to a page about his own flat. So the widening now needs the owner to be empty
        // as well: `CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty` is the platform's own
        // context, and it is the only one that reads across workspaces without saying so.
        b.Entity<AppUser>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<Property>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<PropertyFeature>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Project>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<Developer>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<Team>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<MediaAsset>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<MediaVariant>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Lead>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<LeadAssignment>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<EmailCampaign>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<EmailRecipient>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<EmailSuppression>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<SitePage>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<SiteSection>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<SectionItem>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<SiteSetting>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<NavItem>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Translation>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Subscription>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<ComponentPermission>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<UploadSession>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<PasswordResetToken>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Viewing>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<Contract>().HasQueryFilter(e => e.DeletedAt == null && (CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId));
        b.Entity<ContractTemplate>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);
        b.Entity<ContractDocument>().HasQueryFilter(e => CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || e.TenantId == CurrentTenantId);

        // The owner filters, which fail closed where these fail open. Written in Data/OwnershipModel.cs.
        b.ConfigureOwnershipFilters(this);

        // SQLite has no native DateTimeOffset ordering; store it as a sortable binary value in development.
        if (Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach (var entityType in b.Model.GetEntityTypes())
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
                    property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
            }
        }
    }
}
