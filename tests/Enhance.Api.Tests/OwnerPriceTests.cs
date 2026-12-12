using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The owner's number, the private offer, and the gate that stops a company publishing a unit it holds no appointment
/// to. The rules are covered by the ownership tests; these hold the door and the two places where a company could
/// otherwise write the owner's number or publish without permission.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OwnerPriceTests
{
    private readonly ApiFactory _factory;

    public OwnerPriceTests(ApiFactory factory) => _factory = factory;

    private static DateOnly CairoToday()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    private async Task<(string Token, Guid Id)> NewOwnerAsync()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var created = await api.PostAsync("/api/owner/auth/signup", new
        {
            fullName = $"Owner {tag}",
            email = $"owner-{tag}@alpha.local",
            phone = "+201000000003",
            password = "Owner!Pass1"
        });
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());

        var body = await created.BodyAsync();
        var id = body.GetProperty("owner").GetProperty("id").GetGuid();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var owner = await db.OwnerAccounts.IgnoreQueryFilters().FirstAsync(o => o.Id == id);
        owner.Status = OwnerVerificationStatus.Verified;
        await db.SaveChangesAsync();

        return (body.GetProperty("token").GetString()!, id);
    }

    private async Task LicenceAlphaAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == _factory.AlphaTenantId);
        tenant.LicenceVerifiedAt = DateTimeOffset.UtcNow;
        tenant.LicenceNumber = "LIC-0002";
        await db.SaveChangesAsync();
    }

    private async Task<Guid> NewUnitAsync(string ownerToken, decimal price = 4_250_000m)
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var created = await api.PostAsync("/api/owner/units", new
        {
            projectName = $"Project {tag}",
            building = "B",
            unitNumber = $"7{tag}",
            city = "Cairo",
            district = "New Cairo",
            areaSqm = 150.0,
            bedrooms = 3,
            bathrooms = 2,
            type = "Apartment",
            askingPrice = price
        }, ownerToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> AppointAlphaAsync(string ownerToken, Guid unitId)
    {
        using var api = new Api(_factory);
        await LicenceAlphaAsync();
        var today = CairoToday();
        var asked = await api.PostAsync($"/api/units/{unitId}/appointments", new
        {
            mode = "Shared",
            start = today,
            end = today.AddMonths(1),
            commissionPercent = 2.5m,
            leadSplitPercent = 50m
        }, _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(asked.IsSuccessStatusCode, await asked.TextAsync());
        var appointmentId = (await asked.BodyAsync()).GetProperty("id").GetGuid();

        var approved = await api.PostAsync($"/api/owner/appointments/{appointmentId}/approve", new { note = "ok" },
            ownerToken);
        Assert.True(approved.IsSuccessStatusCode, await approved.TextAsync());
        return appointmentId;
    }

    /// <summary>Link one of the workspace's listings to the owner's unit, the way a broker's listing would be linked.</summary>
    private async Task<Guid> LinkListingAsync(Guid unitId, decimal price, bool isPublished = true)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var property = await db.Properties.IgnoreQueryFilters()
            .FirstAsync(p => p.TenantId == _factory.AlphaTenantId && p.DeletedAt == null);
        property.UnitId = unitId;
        property.Price = price;
        property.IsPublished = isPublished;
        await db.SaveChangesAsync();
        return property.Id;
    }

    private async Task<object> ListingBodyAsync(Guid propertyId, decimal price, bool isPublished)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = await db.Properties.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == propertyId);

        return new
        {
            title = p.Title,
            description = p.Description,
            type = p.Type.ToString(),
            category = p.Category,
            status = p.Status.ToString(),
            price,
            currency = p.Currency,
            bedrooms = p.Bedrooms,
            bathrooms = p.Bathrooms,
            areaSqm = p.AreaSqm,
            parkingSpaces = p.ParkingSpaces,
            floor = p.Floor,
            city = p.City,
            district = p.District,
            address = p.Address,
            latitude = p.Latitude,
            longitude = p.Longitude,
            projectId = p.ProjectId,
            agentId = p.AgentId,
            isPublished,
            isFeatured = p.IsFeatured,
            slug = p.Slug,
            features = Array.Empty<string>()
        };
    }

    [Fact]
    public async Task An_owner_moves_his_price_and_the_history_shows_every_move()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);

        var moved = await api.PostAsync($"/api/owner/units/{unitId}/price", new { price = 4_000_000m, note = "reduced" }, token);
        Assert.True(moved.IsSuccessStatusCode, await moved.TextAsync());

        var history = await api.GetAsync($"/api/owner/units/{unitId}/price-events", token);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var events = (await history.BodyAsync()).EnumerateArray().ToList();

        // The registration and the move: a price never exists without the event that explains it.
        Assert.Equal(2, events.Count);
        Assert.Equal(4_000_000m, events[0].GetProperty("price").GetDecimal());
        Assert.Equal("OwnerSet", events[0].GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_company_cannot_edit_the_price_of_a_listing_linked_to_a_unit()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        var propertyId = await LinkListingAsync(unitId, 4_250_000m);

        var body = await ListingBodyAsync(propertyId, 3_100_000m, isPublished: true);
        var refused = await api.PutAsync($"/api/admin/properties/{propertyId}", body, _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var detail = (await refused.BodyAsync()).GetProperty("detail").GetString()!;
        Assert.Contains("set by its owner", detail);
        Assert.Contains("4250000", detail);
    }

    [Fact]
    public async Task A_linked_listing_cannot_be_published_without_a_live_appointment_and_can_once_it_holds_one()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        var propertyId = await LinkListingAsync(unitId, 4_250_000m, isPublished: false);

        var publish = await ListingBodyAsync(propertyId, 4_250_000m, isPublished: true);
        var refused = await api.PutAsync($"/api/admin/properties/{propertyId}", publish, _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("appointment", (await refused.BodyAsync()).GetProperty("detail").GetString()!);

        // The check a screen calls answers the same question the refusal does.
        var check = await api.GetAsync($"/api/units/{unitId}/publish-check", _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, check.StatusCode);

        await AppointAlphaAsync(token, unitId);

        var allowed = await api.PutAsync($"/api/admin/properties/{propertyId}", publish, _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.True(allowed.IsSuccessStatusCode, await allowed.TextAsync());

        var may = await api.GetAsync($"/api/units/{unitId}/publish-check", _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, may.StatusCode);
        Assert.True((await may.BodyAsync()).GetProperty("mayPublish").GetBoolean());
    }

    [Fact]
    public async Task A_company_asks_and_the_owner_accepts_and_the_linked_listing_follows_his_number()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        await AppointAlphaAsync(token, unitId);
        var propertyId = await LinkListingAsync(unitId, 4_250_000m);

        var asked = await api.PostAsync($"/api/units/{unitId}/price-requests", new { price = 4_100_000m, note = "market" },
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(asked.IsSuccessStatusCode, await asked.TextAsync());
        var requestId = (await asked.BodyAsync()).GetProperty("id").GetGuid();

        var mine = await api.GetAsync("/api/owner/price-requests", token);
        var row = Assert.Single((await mine.BodyAsync()).EnumerateArray()
            .Where(r => r.GetProperty("id").GetGuid() == requestId));
        Assert.Equal("Pending", row.GetProperty("status").GetString());
        using (var names = _factory.Services.CreateScope())
        {
            var tenants = names.ServiceProvider.GetRequiredService<AppDbContext>();
            var expected = await tenants.Tenants.IgnoreQueryFilters()
                .Where(t => t.Id == _factory.AlphaTenantId).Select(t => t.Name).FirstAsync();
            Assert.Equal(expected, row.GetProperty("companyName").GetString());
        }

        var decided = await api.PostAsync($"/api/owner/price-requests/{requestId}/decide",
            new { accept = true, note = "agreed" }, token);
        Assert.True(decided.IsSuccessStatusCode, await decided.TextAsync());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var listing = await db.Properties.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == propertyId);
        Assert.Equal(4_100_000m, listing.Price);
    }

    [Fact]
    public async Task A_declined_price_request_moves_nothing_and_says_so()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        await AppointAlphaAsync(token, unitId);

        var asked = await api.PostAsync($"/api/units/{unitId}/price-requests", new { price = 3_000_000m },
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        var requestId = (await asked.BodyAsync()).GetProperty("id").GetGuid();

        var decided = await api.PostAsync($"/api/owner/price-requests/{requestId}/decide",
            new { accept = false, note = "too low" }, token);

        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        var body = await decided.BodyAsync();
        Assert.False(body.GetProperty("accepted").GetBoolean());
        // The client reads the decision from the status, not from the fact that it was answered at all.
        Assert.Equal("Declined", body.GetProperty("status").GetString());
        Assert.Contains("has not moved", body.GetProperty("message").GetString()!);

        var one = await api.GetAsync($"/api/owner/units/{unitId}", token);
        Assert.Equal(4_250_000m, (await one.BodyAsync()).GetProperty("askingPrice").GetDecimal());
    }

    [Fact]
    public async Task An_offer_is_for_one_named_buyer_and_stops_when_the_owner_takes_it_back()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        await AppointAlphaAsync(token, unitId);

        var enquiry = await api.PostAsync($"/api/units/{unitId}/enquiries",
            new { buyerName = "Sara Buyer", buyerPhone = "+201000000099" },
            _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(enquiry.IsSuccessStatusCode, await enquiry.TextAsync());
        var enquiryId = (await enquiry.BodyAsync()).GetProperty("id").GetGuid();

        var created = await api.PostAsync($"/api/owner/units/{unitId}/offers",
            new { percentage = 5m, days = 7, unitEnquiryId = enquiryId }, token);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var offer = await created.BodyAsync();
        Assert.Equal(4_037_500m, offer.GetProperty("offeredPrice").GetDecimal());
        Assert.Equal(4_250_000m, offer.GetProperty("referencePrice").GetDecimal());
        var offerId = offer.GetProperty("id").GetGuid();

        var seen = await api.GetAsync($"/api/units/{unitId}/offers", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Single((await seen.BodyAsync()).EnumerateArray());

        var withdrawn = await api.DeleteAsync($"/api/owner/offers/{offerId}", token);
        Assert.True(withdrawn.IsSuccessStatusCode, await withdrawn.TextAsync());

        var after = await api.GetAsync($"/api/units/{unitId}/offers", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Empty((await after.BodyAsync()).EnumerateArray());
    }

    [Fact]
    public async Task An_offer_without_a_buyer_is_refused_with_a_sentence()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync();
        var unitId = await NewUnitAsync(token);
        await AppointAlphaAsync(token, unitId);

        var refused = await api.PostAsync($"/api/owner/units/{unitId}/offers",
            new { percentage = 5m, days = 7, unitEnquiryId = (Guid?)null }, token);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("one buyer", (await refused.BodyAsync()).GetProperty("detail").GetString()!);
    }
}
