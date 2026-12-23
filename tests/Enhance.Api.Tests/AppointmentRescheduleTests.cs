using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Moving an appointment to another time from the calendar. Two questions decide every call: may this person touch
/// this appointment, and is the new time acceptable. Both come from code the other routes already use, so these
/// tests are about the answers, not about new rules.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AppointmentRescheduleTests
{
    private readonly ApiFactory _factory;

    public AppointmentRescheduleTests(ApiFactory factory) => _factory = factory;

    private static async Task<Guid> UnitAsync(Api api)
    {
        var body = await (await api.GetAsync("/api/properties?pageSize=1", slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    /// <summary>
    /// The hours the picker offers, asked the way the caller is about to use them: when the booking names a broker, the
    /// picker is asked about that broker, because an hour is only free for the desk if the person whose diary it lands
    /// on is free in it. Without a broker the answer is about the unit and whoever the routing would choose.
    /// </summary>
    private static async Task<List<string>> SlotsAsync(Api api, Guid propertyId, Guid? brokerId = null)
    {
        var url = $"/api/viewings/availability?propertyId={propertyId}&days=14"
                  + (brokerId is { } named ? $"&brokerId={named}" : string.Empty);
        var body = await (await api.GetAsync(url, slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .ToList();
    }

    private static async Task<Guid> MeAsync(Api api, string token) =>
        (await (await api.GetAsync("/api/auth/me", token, ApiFactory.AlphaSlug)).BodyAsync()).GetProperty("id").GetGuid();

    /// <summary>Books the first slot that is actually free, then hands back the appointment and the times still open.</summary>
    private static async Task<(Guid Id, string StartsAt, List<string> Slots)> BookAsync(Api api, string token,
        Guid propertyId, Guid? brokerId, string email)
    {
        // A booking with no broker named lands on the caller's own diary, so that is the diary the picker has to be
        // asked about; otherwise it offers hours the desk's own booking refuses, and the test measures that instead.
        var asked = brokerId ?? await MeAsync(api, token);
        var slots = await SlotsAsync(api, propertyId, asked);
        foreach (var slot in slots.Take(30))
        {
            var response = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId, brokerId, name = "Move Tester", email, phone = "+201124861015", startsAt = slot, notes = (string?)null
            }, token, ApiFactory.AlphaSlug);
            if (response.StatusCode == HttpStatusCode.Conflict) continue;
            var body = await response.BodyAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
            // The same diary the booking went on: an hour the picker offers to the unit is not necessarily an hour
            // the broker whose calendar this is can take.
            var fresh = await SlotsAsync(api, propertyId, asked);
            return (body.GetProperty("id").GetGuid(), body.GetProperty("startsAt").GetString()!, fresh);
        }
        throw new Xunit.Sdk.XunitException("No free slot was left to book in this suite.");
    }

    [Fact]
    public async Task An_admin_moves_an_appointment_to_a_free_time()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var (id, startsAt, slots) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-{Guid.NewGuid():N}@example.com");
        var target = slots.First(slot => slot != startsAt);

        var response = await api.PatchAsync($"/api/admin/appointments/{id}/time", new { startsAt = target },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.TextAsync());
        var body = await response.BodyAsync();
        Assert.Equal(DateTimeOffset.Parse(target).ToUniversalTime(), DateTimeOffset.Parse(body.GetProperty("startsAt").GetString()!).ToUniversalTime());
        Assert.Equal(sales, body.GetProperty("ownerId").GetGuid());
    }

    [Fact]
    public async Task A_broker_moves_their_own_appointment()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var me = await MeAsync(api, _factory.SalesToken);
        var (id, startsAt, slots) = await BookAsync(api, _factory.SalesToken, unit, me,
            $"move-own-{Guid.NewGuid():N}@example.com");
        var target = slots.First(slot => slot != startsAt);

        var response = await api.PatchAsync($"/api/admin/appointments/{id}/time", new { startsAt = target },
            _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.TextAsync());
    }

    [Fact]
    public async Task A_broker_cannot_move_a_colleagues_appointment()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var (id, startsAt, slots) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-other-{Guid.NewGuid():N}@example.com");

        // A manager holds the team calendar, so the broker below is the caller without it: booking for the sales
        // account then moving it as somebody who does not hold that account's diary must be refused.
        var other = await MeAsync(api, _factory.ManagerToken);
        var mine = await BookAsync(api, _factory.ManagerToken, unit, other, $"move-mgr-{Guid.NewGuid():N}@example.com");
        var response = await api.PatchAsync($"/api/admin/appointments/{mine.Id}/time",
            new { startsAt = mine.Slots.First(slot => slot != mine.StartsAt) }, _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(Guid.Empty, id);
        Assert.False(string.IsNullOrEmpty(startsAt));
    }

    [Fact]
    public async Task Moving_onto_a_taken_time_is_refused_with_alternatives()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var (firstId, firstStart, _) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-a-{Guid.NewGuid():N}@example.com");
        var (secondId, _, _) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-b-{Guid.NewGuid():N}@example.com");

        var response = await api.PatchAsync($"/api/admin/appointments/{secondId}/time",
            new { startsAt = firstStart }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.BodyAsync();
        Assert.True(problem.TryGetProperty("alternatives", out var alternatives));
        Assert.NotEqual(JsonValueKind.Null, alternatives.ValueKind);
        Assert.NotEqual(Guid.Empty, firstId);
    }

    [Fact]
    public async Task A_time_off_the_grid_is_refused()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var (id, startsAt, _) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-grid-{Guid.NewGuid():N}@example.com");
        var odd = DateTimeOffset.Parse(startsAt).AddMinutes(7).ToString("O");

        var response = await api.PatchAsync($"/api/admin/appointments/{id}/time", new { startsAt = odd },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_cancelled_appointment_cannot_be_moved()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var (id, startsAt, slots) = await BookAsync(api, _factory.OperatorToken, unit, sales,
            $"move-dead-{Guid.NewGuid():N}@example.com");

        var cancel = await api.PatchAsync($"/api/admin/viewings/{id}/status", new { status = "cancelled" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.TextAsync());

        var response = await api.PatchAsync($"/api/admin/appointments/{id}/time",
            new { startsAt = slots.First(slot => slot != startsAt) }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
    [Fact]
    public async Task A_picker_that_names_the_broker_does_not_offer_a_time_they_are_booked_on_another_unit()
    {
        using var api = new Api(_factory);
        var items = (await (await api.GetAsync("/api/properties?pageSize=2", slug: ApiFactory.AlphaSlug)).BodyAsync())
            .GetProperty("items");
        var unitA = items[0].GetProperty("id").GetGuid();
        var unitB = items[1].GetProperty("id").GetGuid();
        Assert.NotEqual(unitA, unitB);
        var sales = await MeAsync(api, _factory.SalesToken);

        // Find an hour the picker on unit B is offering, then book that broker on unit A at it.
        string? bookedAt = null;
        foreach (var slot in (await SlotsAsync(api, unitB)).Take(30))
        {
            var response = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId = unitA, brokerId = sales, name = "Picker Tester",
                email = $"picker-{Guid.NewGuid():N}@example.com", phone = "+201124861015", startsAt = slot,
                notes = (string?)null
            }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            if (response.StatusCode == HttpStatusCode.Conflict) continue;
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
            bookedAt = slot;
            break;
        }
        Assert.NotNull(bookedAt);

        // The picker on unit B, naming that broker, does not offer the hour they are already booked on unit A.
        var withBroker = await (await api.GetAsync(
            $"/api/viewings/availability?propertyId={unitB}&brokerId={sales}&days=14", slug: ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(withBroker.GetProperty("slots").EnumerateArray(),
            slot => slot.GetProperty("startsAt").GetString() == bookedAt && !slot.GetProperty("available").GetBoolean());

        // Without a broker the read still answers about unit B's own diary: an hour the unit itself has booked is not
        // offered, whoever happens to be free to take it. What changed is the other half - the picker no longer
        // promises an hour to a visitor when nobody could take it (ViewingPickerUnionTests holds that side).
        string? unitSlot = null;
        foreach (var slot in (await SlotsAsync(api, unitB)).Take(5))
        {
            var response = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId = unitB, brokerId = (Guid?)null, name = "Unit Diary Tester",
                email = $"unit-{Guid.NewGuid():N}@example.com", phone = "+201124861015", startsAt = slot,
                notes = (string?)null
            }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            if (response.StatusCode == HttpStatusCode.Conflict) continue;
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
            unitSlot = slot;
            break;
        }
        Assert.NotNull(unitSlot);

        var withoutBroker = await (await api.GetAsync($"/api/viewings/availability?propertyId={unitB}&days=14",
            slug: ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(withoutBroker.GetProperty("slots").EnumerateArray(),
            slot => slot.GetProperty("startsAt").GetString() == unitSlot && !slot.GetProperty("available").GetBoolean());
    }
}
