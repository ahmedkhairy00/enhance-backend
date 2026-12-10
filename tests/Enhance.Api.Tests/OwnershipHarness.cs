using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Configuration;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Tests;

/// <summary>
/// A real database with the real model on it, and a way to be each principal in turn.
///
/// The owner side is tested without a server on purpose: the questions are about what the model allows, and asking
/// them through HTTP would test the endpoints that do not exist yet. What is exercised is the part that would be
/// expensive to get wrong: the query filters, the indexes that hold the invariants, and the services that decide.
/// </summary>
internal sealed class OwnershipHarness : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public TestTenantContext Tenant { get; } = new();
    public TestOwnerContext Owner { get; } = new();
    public OwnershipOptions Options { get; } = new() { TimeZone = "Africa/Cairo" };

    public Guid CompanyA { get; } = Guid.NewGuid();
    public Guid CompanyB { get; } = Guid.NewGuid();
    public Guid CompanyC { get; } = Guid.NewGuid();
    public Guid CompanyD { get; } = Guid.NewGuid();
    public Guid UnlicensedCompany { get; } = Guid.NewGuid();

    public Guid OwnerA { get; } = Guid.NewGuid();
    public Guid OwnerB { get; } = Guid.NewGuid();

    public Guid BrokerA { get; } = Guid.NewGuid();
    public Guid BrokerB { get; } = Guid.NewGuid();

    public Guid UnitId { get; private set; }

    /// <summary>The asking price the seeded unit carries, so a test can say what it expects without retyping it.</summary>
    public const decimal AskingPrice = 5_000_000m;

    public IOptions<OwnershipOptions> OptionsAccessor => Microsoft.Extensions.Options.Options.Create(Options);

    public OwnershipHarness()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using var db = AsPlatform();
        db.Database.EnsureCreated();
        Seed(db);
        db.SaveChanges();
        UnitId = db.OwnerUnits.IgnoreQueryFilters().Select(u => u.Id).First();
    }

    public AppDbContext AsPlatform()
    {
        Tenant.Clear();
        Owner.Clear();
        return NewContext();
    }

    public AppDbContext AsOwner(Guid ownerAccountId)
    {
        Tenant.Clear();
        Owner.Set(ownerAccountId);
        return NewContext();
    }

    public AppDbContext AsCompany(Guid tenantId)
    {
        Owner.Clear();
        Tenant.Set(tenantId);
        return NewContext();
    }

    public AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options, Tenant, Owner);

    private void Seed(AppDbContext db)
    {
        foreach (var (id, name, licensed) in new[]
                 {
                     (CompanyA, "Alpha Realty", true), (CompanyB, "Beta Realty", true),
                     (CompanyC, "Gamma Realty", true), (CompanyD, "Delta Realty", true),
                     (UnlicensedCompany, "Unlicensed Realty", false)
                 })
        {
            db.Tenants.Add(new Tenant
            {
                Id = id,
                Slug = name.Replace(' ', '-').ToLowerInvariant(),
                Name = name,
                LicenceNumber = licensed ? "LIC-" + name[..3] : null,
                LicenceVerifiedAt = licensed ? DateTimeOffset.UtcNow : null
            });
        }

        db.Users.Add(new AppUser { Id = BrokerA, TenantId = CompanyA, UserName = "broker-a@alpha.local", Email = "broker-a@alpha.local", FullName = "Broker A", EmailConfirmed = true });
        db.Users.Add(new AppUser { Id = BrokerB, TenantId = CompanyB, UserName = "broker-b@beta.local", Email = "broker-b@beta.local", FullName = "Broker B", EmailConfirmed = true });

        db.OwnerAccounts.Add(new OwnerAccount
        {
            Id = OwnerA, FullName = "Owner A", Email = "owner-a@example.com", Phone = "+201000000001",
            NationalId = "29001011234567", Status = OwnerVerificationStatus.Verified,
            SubmittedAt = DateTimeOffset.UtcNow, VerifiedAt = DateTimeOffset.UtcNow
        });
        db.OwnerAccounts.Add(new OwnerAccount
        {
            Id = OwnerB, FullName = "Owner B", Email = "owner-b@example.com", Phone = "+201000000002",
            NationalId = "29001011234568", Status = OwnerVerificationStatus.Verified,
            SubmittedAt = DateTimeOffset.UtcNow, VerifiedAt = DateTimeOffset.UtcNow
        });

        db.OwnerUnits.Add(new OwnerUnit
        {
            OwnerAccountId = OwnerA,
            ProjectName = "Palm Hills",
            Building = "B12",
            UnitNumber = "304",
            City = "Cairo",
            District = "New Cairo",
            AreaSqm = 145,
            Type = PropertyType.Apartment,
            DedupKey = "u:palm hills|b12|304",
            IdentitySource = UnitIdentitySource.UnitNumber,
            AskingPrice = AskingPrice,
            PriceChangedAt = DateTimeOffset.UtcNow,
            Status = UnitVerificationStatus.Verified
        });
    }

    /// <summary>A company's listing. <paramref name="unitId"/> null is a listing the company wrote about a flat no owner registered.</summary>
    public async Task<Guid> SeedListingAsync(Guid tenantId, Guid? unitId, decimal price, bool published = true)
    {
        await using var db = AsPlatform();
        var listing = new Property
        {
            TenantId = tenantId,
            Slug = "listing-" + Guid.NewGuid().ToString("N")[..10],
            Title = "Apartment",
            City = "Cairo",
            District = "New Cairo",
            Price = price,
            IsPublished = published,
            UnitId = unitId,
            PriceChangedAt = unitId is null ? null : DateTimeOffset.UtcNow
        };
        db.Properties.Add(listing);
        await db.SaveChangesAsync();
        return listing.Id;
    }

    /// <summary>A buyer registered by a company, which is what an offer has to name.</summary>
    public async Task<Guid> SeedEnquiryAsync(Guid tenantId, string phone, DateTimeOffset now)
    {
        await using var db = AsCompany(tenantId);
        var outcome = await new Enhance.Api.Features.Ownership.LeadClaimBook(db, OptionsAccessor)
            .RegisterAsync(tenantId, UnitId, null, "Buyer", phone, null, now);
        if (!outcome.Ok) throw new InvalidOperationException(outcome.Refusal!.Message);
        return outcome.Value!.Id;
    }

    /// <summary>An appointment written straight into the table, for the tests that are about the model and not the service.</summary>
    public async Task<UnitAppointment> SeedAppointmentAsync(Guid tenantId, AppointmentMode mode, DateOnly start,
        DateOnly end, AppointmentStatus status = AppointmentStatus.Active, Guid? unitId = null, Guid? brokerId = null)
    {
        await using var db = AsPlatform();
        var unit = await db.OwnerUnits.IgnoreQueryFilters().FirstAsync(u => u.Id == (unitId ?? UnitId));
        var appointment = new UnitAppointment
        {
            UnitId = unit.Id,
            OwnerAccountId = unit.OwnerAccountId,
            CompanyTenantId = tenantId,
            BrokerUserId = brokerId ?? (tenantId == CompanyA ? BrokerA : BrokerB),
            Mode = mode,
            StartDate = start,
            EndDate = end,
            CommissionPercent = 2.5m,
            Status = status,
            CreatedByUserId = brokerId ?? BrokerA,
            ApprovedByOwnerAccountId = status == AppointmentStatus.Active ? unit.OwnerAccountId : null,
            ApprovedAt = status == AppointmentStatus.Active ? DateTimeOffset.UtcNow : null
        };
        db.UnitAppointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment;
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }
}

internal sealed class TestTenantContext : ITenantContext
{
    public Guid TenantId { get; private set; }
    public string? Slug => TenantId == Guid.Empty ? null : "workspace";
    public string? ConnectionString => null;
    public bool IsResolved => TenantId != Guid.Empty;

    public void Set(Tenant tenant) => TenantId = tenant.Id;
    public void Set(Guid tenantId) => TenantId = tenantId;
    public void Clear() => TenantId = Guid.Empty;
}

internal sealed class TestOwnerContext : IOwnerContext
{
    public Guid OwnerAccountId { get; private set; }
    public bool IsResolved => OwnerAccountId != Guid.Empty;

    public void Set(Guid ownerAccountId) => OwnerAccountId = ownerAccountId;
    public void Clear() => OwnerAccountId = Guid.Empty;
}
