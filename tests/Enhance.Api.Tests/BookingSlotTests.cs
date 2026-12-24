using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The booking form is the second anonymous write on the public site, and it puts a real appointment on a real
/// person's calendar. Two guarantees: it is rate limited like the enquiry form, and the database, not the check
/// before the write, is what stops two people booking one advisor into one slot.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BookingSlotTests
{
    private readonly ApiFactory _factory;

    public BookingSlotTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public void The_booking_route_carries_the_public_write_ceiling()
    {
        var endpoint = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => (e.RoutePattern.RawText ?? string.Empty).Trim('/') == "api/viewings"
                         && e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);

        var limiter = endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>();
        Assert.NotNull(limiter);
        Assert.Equal("publicWrites", limiter!.PolicyName);
    }

    [Fact]
    public async Task The_database_refuses_a_second_live_appointment_for_one_advisor_at_one_slot()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var property = await db.Properties.FirstAsync();
        var owner = await db.Users.FirstAsync();
        var start = DateTimeOffset.UtcNow.AddDays(4);

        db.Viewings.Add(new Viewing
        {
            TenantId = property.TenantId, PropertyId = property.Id, Name = "First Visitor",
            Email = "first@example.com", StartsAt = start, OwnerId = owner.Id
        });
        await db.SaveChangesAsync();

        db.Viewings.Add(new Viewing
        {
            TenantId = property.TenantId, PropertyId = property.Id, Name = "Second Visitor",
            Email = "second@example.com", StartsAt = start, OwnerId = owner.Id
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_cancelled_appointment_gives_the_slot_back()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var property = await db.Properties.FirstAsync();
        var owner = await db.Users.FirstAsync();
        var start = DateTimeOffset.UtcNow.AddDays(5);

        db.Viewings.Add(new Viewing
        {
            TenantId = property.TenantId, PropertyId = property.Id, Name = "Cancelled Visitor",
            Email = "cancelled@example.com", StartsAt = start, OwnerId = owner.Id,
            Status = ViewingStatus.Cancelled
        });
        await db.SaveChangesAsync();

        db.Viewings.Add(new Viewing
        {
            TenantId = property.TenantId, PropertyId = property.Id, Name = "Replacement Visitor",
            Email = "replacement@example.com", StartsAt = start, OwnerId = owner.Id
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Two_requests_for_one_slot_at_the_same_time_leave_one_appointment()
    {
        using var api = new Api(_factory);

        var properties = await (await api.GetAsync("/api/properties", slug: ApiFactory.AlphaSlug)).BodyAsync();
        var propertyId = properties.GetProperty("items")[0].GetProperty("id").GetGuid();

        var availability = await (await api.GetAsync(
            $"/api/viewings/availability?propertyId={propertyId}&days=14", slug: ApiFactory.AlphaSlug)).BodyAsync();
        var slot = availability.GetProperty("slots").EnumerateArray()
            .First(s => s.GetProperty("available").GetBoolean()).GetProperty("startsAt").GetString();

        var body = new
        {
            propertyId, startsAt = slot, name = "Race Visitor",
            email = $"race-{Guid.NewGuid():N}@example.com", phone = "+201124861015"
        };

        var first = api.PostAsync("/api/viewings", body, slug: ApiFactory.AlphaSlug);
        var second = api.PostAsync("/api/viewings", body, slug: ApiFactory.AlphaSlug);
        var answers = await Task.WhenAll(first, second);

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        var refused = answers.Single(a => a.StatusCode != HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        // The refusal is the shape the public form shows, with something to offer instead of a bare 500.
        var problem = await refused.BodyAsync();
        Assert.Equal("That time was just taken", problem.GetProperty("title").GetString());
        Assert.True(problem.TryGetProperty("alternatives", out _));
    }
}
