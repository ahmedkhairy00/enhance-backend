using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Attaching a listing to an owner's unit, in the shape where the appointment is the permission and the picker is the
/// only list.
///
/// The rules live in the ownership services. What these hold is the door: the picker offers only units this company is
/// appointed to, the write refuses a unit it is not, attaching carries the owner's number onto the listing, and
/// unlinking changes nothing but the link.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class UnitLinkTests
{
    private readonly ApiFactory _factory;

    public UnitLinkTests(ApiFactory factory) => _factory = factory;

    private static DateOnly CairoToday()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    /// <summary>A verified owner with one flat, and optionally a live appointment for the Alpha workspace.</summary>
    private async Task<(Guid UnitId, decimal AskingPrice)> SeedUnitAsync(bool appointed)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var today = CairoToday();
        // The appointment's broker is a real person in the workspace: both user columns are foreign keys.
        var brokerId = await db.Users.IgnoreQueryFilters()
            .Where(u => u.TenantId == _factory.AlphaTenantId).Select(u => u.Id).FirstAsync();

        var owner = new OwnerAccount
        {
            FullName = "Owner Link",
            Email = $"owner-link-{Guid.NewGuid().ToString("N")[..6]}@alpha.local",
            Phone = "+201000000004",
            Status = OwnerVerificationStatus.Verified,
            IsActive = true
        };
        db.OwnerAccounts.Add(owner);

        var unit = new OwnerUnit
        {
            OwnerAccountId = owner.Id,
            ProjectName = $"Project {Guid.NewGuid().ToString("N")[..6]}",
            Building = "C",
            UnitNumber = $"9{Guid.NewGuid().ToString("N")[..4]}",
            City = "Cairo",
            District = "New Cairo",
            AreaSqm = 150,
            Type = PropertyType.Apartment,
            AskingPrice = 4_250_000m,
            Currency = "EGP",
            DedupKey = $"u:{Guid.NewGuid():N}",
            IdentitySource = UnitIdentitySource.UnitNumber,
            Status = UnitVerificationStatus.Verified
        };
        db.OwnerUnits.Add(unit);

        if (appointed)
        {
            db.UnitAppointments.Add(new UnitAppointment
            {
                UnitId = unit.Id,
                OwnerAccountId = owner.Id,
                CompanyTenantId = _factory.AlphaTenantId,
                BrokerUserId = brokerId,
                Mode = AppointmentMode.Shared,
                StartDate = today.AddDays(-1),
                EndDate = today.AddDays(30),
                CommissionPercent = 2.5m,
                LeadSplitPercent = 50m,
                Status = AppointmentStatus.Active,
                CreatedByUserId = brokerId
            });
        }

        await db.SaveChangesAsync();
        return (unit.Id, unit.AskingPrice);
    }

    private static object ListingBody(string tag, decimal price, bool isPublished, Guid? unitId) => new
    {
        title = $"Listing {tag}",
        description = "A flat",
        type = "Apartment",
        status = "Available",
        price,
        currency = "EGP",
        bedrooms = 3,
        bathrooms = 2,
        areaSqm = 150.0,
        parkingSpaces = 1,
        floor = 3,
        city = "Cairo",
        district = "New Cairo",
        address = "12 Nile Street",
        isPublished,
        isFeatured = false,
        features = Array.Empty<string>(),
        slug = (string?)null,
        unitId
    };

    [Fact]
    public async Task The_picker_offers_only_the_units_this_company_is_appointed_to()
    {
        using var api = new Api(_factory);
        var (freeUnit, _) = await SeedUnitAsync(appointed: false);
        var (appointedUnit, askingPrice) = await SeedUnitAsync(appointed: true);

        var list = await api.GetAsync("/api/units/available", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var rows = (await list.BodyAsync()).EnumerateArray().ToList();
        var row = Assert.Single(rows.Where(r => r.GetProperty("unitId").GetGuid() == appointedUnit));
        Assert.Equal(askingPrice, row.GetProperty("askingPrice").GetDecimal());
        Assert.DoesNotContain(rows, r => r.GetProperty("unitId").GetGuid() == freeUnit);
    }

    [Fact]
    public async Task A_listing_cannot_be_attached_to_a_unit_the_company_does_not_hold()
    {
        using var api = new Api(_factory);
        var (freeUnit, _) = await SeedUnitAsync(appointed: false);

        var refused = await api.PostAsync("/api/admin/properties",
            ListingBody(Guid.NewGuid().ToString("N")[..6], 3_000_000m, isPublished: false, unitId: freeUnit),
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("appointment", (await refused.BodyAsync()).GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task Attaching_a_listing_carries_the_owner_s_number_onto_it()
    {
        using var api = new Api(_factory);
        var (unitId, askingPrice) = await SeedUnitAsync(appointed: true);

        var created = await api.PostAsync("/api/admin/properties",
            ListingBody(Guid.NewGuid().ToString("N")[..6], 3_000_000m, isPublished: false, unitId: unitId),
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var propertyId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var property = await db.Properties.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == propertyId);
        Assert.Equal(unitId, property.UnitId);
        Assert.Equal(askingPrice, property.Price);
    }

    [Fact]
    public async Task Unlinking_leaves_the_listing_exactly_as_it_was()
    {
        using var api = new Api(_factory);
        var (unitId, askingPrice) = await SeedUnitAsync(appointed: true);

        var created = await api.PostAsync("/api/admin/properties",
            ListingBody(Guid.NewGuid().ToString("N")[..6], 3_000_000m, isPublished: true, unitId: unitId),
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var propertyId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        // Unlinking is a decision about the link, said on purpose with an empty guid: the price the owner set and the
        // published state both stay.
        var unlinked = await api.PutAsync($"/api/admin/properties/{propertyId}",
            ListingBody("unlink", askingPrice, isPublished: true, unitId: Guid.Empty), _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.True(unlinked.IsSuccessStatusCode, await unlinked.TextAsync());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var property = await db.Properties.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == propertyId);
        Assert.Null(property.UnitId);
        Assert.Equal(askingPrice, property.Price);
        Assert.True(property.IsPublished);
    }
}
