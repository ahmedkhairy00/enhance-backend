using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Leads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The picker and the booking must agree about the same hour.
///
/// The picker used to ask only whether the unit's own diary was free, while the booking also needs the advisor the
/// routing picks to be free - so a visitor could be offered a slot that the booking then refused with "That time was
/// just taken". These hold the two halves together: a slot the picker offers is bookable in the same breath, a slot
/// where every candidate is busy is not offered, and when the race does refuse a visitor it names times that can
/// actually be booked.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ViewingPickerUnionTests
{
    private readonly ApiFactory _factory;

    public ViewingPickerUnionTests(ApiFactory factory) => _factory = factory;

    private static async Task<(Guid PropertyId, List<Guid> Candidates)> SubjectAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var routing = scope.ServiceProvider.GetRequiredService<LeadRoutingService>();
        var property = await db.Properties.FirstAsync();
        var ranked = await routing.RankedOwnersAsync(property.Id, property.ProjectId);
        return (property.Id, ranked.Select(row => row.Owner.Id).ToList());
    }

    private static async Task<List<(DateTimeOffset StartsAt, bool Available)>> SlotsAsync(Api api, Guid propertyId)
    {
        var response = await api.GetAsync($"/api/viewings/availability?propertyId={propertyId}&days=14", slug: ApiFactory.AlphaSlug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var body = await response.BodyAsync();
        var slots = new List<(DateTimeOffset, bool)>();
        foreach (var slot in body.GetProperty("slots").EnumerateArray())
        {
            slots.Add((slot.GetProperty("startsAt").GetDateTimeOffset(), slot.GetProperty("available").GetBoolean()));
        }
        return slots;
    }

    private static object Booking(Guid propertyId, DateTimeOffset startsAt) => new
    {
        propertyId,
        name = "Sara Visitor",
        email = $"visitor-{Guid.NewGuid():N}@example.com",
        phone = "+20 100 000 0000",
        startsAt = startsAt.ToString("o"),
        notes = (string?)null,
        company = (string?)null
    };

    [Fact]
    public async Task A_slot_the_picker_offers_is_bookable_in_the_same_breath()
    {
        using var api = new Api(_factory);
        var (propertyId, _) = await SubjectAsync(_factory.Services);

        var slots = await SlotsAsync(api, propertyId);
        var offered = slots.Where(s => s.Available).Select(s => s.StartsAt).ToList();
        Assert.NotEmpty(offered);

        foreach (var start in offered.Take(3))
        {
            var booked = await api.PostAsync("/api/viewings", Booking(propertyId, start), slug: ApiFactory.AlphaSlug);
            Assert.True(booked.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created,
                $"The picker offered {start:o} and the booking answered {(int)booked.StatusCode}: {await booked.TextAsync()}");
        }
    }

    [Fact]
    public async Task A_slot_where_every_candidate_is_busy_is_not_offered()
    {
        using var api = new Api(_factory);
        var (propertyId, candidates) = await SubjectAsync(_factory.Services);
        Assert.NotEmpty(candidates);

        // Take the first slot the picker would offer, then put every person the routing would pick into it on another
        // unit. The unit's own diary stays free, so the old picker would still have offered it.
        var offered = (await SlotsAsync(api, propertyId)).First(s => s.Available).StartsAt;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenantId = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.TenantId).FirstAsync();
        var otherUnit = await db.Properties.FirstAsync(p => p.Id != propertyId);
        foreach (var person in candidates)
        {
            db.Viewings.Add(new Viewing
            {
                TenantId = tenantId,
                PropertyId = otherUnit.Id,
                Name = "Elsewhere",
                Email = $"elsewhere-{Guid.NewGuid():N}@example.com",
                StartsAt = offered,
                DurationMinutes = 30,
                OwnerId = person
            });
        }
        await db.SaveChangesAsync();

        var slots = await SlotsAsync(api, propertyId);
        Assert.False(slots.First(s => s.StartsAt == offered).Available,
            $"{offered:o} was still offered although every candidate is booked at that hour.");
    }

    [Fact]
    public async Task A_refused_booking_names_times_that_can_actually_be_booked()
    {
        using var api = new Api(_factory);
        var (propertyId, candidates) = await SubjectAsync(_factory.Services);
        Assert.NotEmpty(candidates);

        var offered = (await SlotsAsync(api, propertyId)).First(s => s.Available).StartsAt;

        // The race: every candidate is taken between the picker's answer and the booking.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.TenantId).FirstAsync();
            foreach (var person in candidates)
            {
                db.Viewings.Add(new Viewing
                {
                    TenantId = tenantId, PropertyId = propertyId, Name = "Somebody faster",
                    Email = $"faster-{Guid.NewGuid():N}@example.com", StartsAt = offered, DurationMinutes = 30,
                    OwnerId = person
                });
            }
            await db.SaveChangesAsync();
        }

        var refused = await api.PostAsync("/api/viewings", Booking(propertyId, offered), slug: ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var body = await refused.BodyAsync();
        var alternatives = body.GetProperty("alternatives").EnumerateArray()
            .Select(a => a.GetDateTimeOffset()).ToList();
        Assert.NotEmpty(alternatives);

        // And every alternative it named is a slot the picker offers now: a refusal that names times which cannot be
        // booked is the same defect in a different sentence.
        var slots = await SlotsAsync(api, propertyId);
        foreach (var alternative in alternatives)
        {
            Assert.True(slots.First(s => s.StartsAt == alternative).Available,
                $"The refusal offered {alternative:o}, which the picker does not offer.");
        }
    }
}
