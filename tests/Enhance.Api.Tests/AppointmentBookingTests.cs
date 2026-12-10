using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Booking an appointment from the back office. The desk writes it straight onto a broker's diary, so the two things
/// worth proving are that the customer and the time are checked by the same rules the public form uses, and that the
/// team boundary decides whose diary it may land on.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AppointmentBookingTests
{
    private readonly ApiFactory _factory;

    public AppointmentBookingTests(ApiFactory factory) => _factory = factory;

    private static async Task<Guid> UnitAsync(Api api)
    {
        var body = await (await api.GetAsync("/api/properties?pageSize=1", slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    /// <summary>The times the desk would offer for that unit, in the order it offers them.</summary>
    private static async Task<List<string>> SlotsAsync(Api api, Guid propertyId)
    {
        var body = await (await api.GetAsync($"/api/viewings/availability?propertyId={propertyId}&days=14",
            slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .ToList();
    }

    /// <summary>Books the first slot the API actually accepts, because the suite shares one database and a diary fills up.</summary>
    private static async Task<(HttpResponseMessage Response, JsonElement Body)> BookAsync(Api api, string token,
        Guid propertyId, Guid? brokerId, IReadOnlyList<string> slots, string email)
    {
        HttpResponseMessage? last = null;
        foreach (var slot in slots.Take(30))
        {
            var attempt = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId, brokerId, name = "Desk Visitor", email, phone = "+201124861015", startsAt = slot,
                notes = "Booked at the desk"
            }, token, ApiFactory.AlphaSlug);
            if (attempt.StatusCode == HttpStatusCode.Conflict) { last = attempt; continue; }
            return (attempt, await attempt.BodyAsync());
        }
        Assert.NotNull(last);
        return (last!, await last!.BodyAsync());
    }

    private static async Task<Guid> MeAsync(Api api, string token) =>
        (await (await api.GetAsync("/api/auth/me", token, ApiFactory.AlphaSlug)).BodyAsync()).GetProperty("id").GetGuid();

    [Fact]
    public async Task An_admin_books_for_a_broker_and_it_lands_on_that_brokers_calendar()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var slots = await SlotsAsync(api, unit);
        var sales = await MeAsync(api, _factory.SalesToken);

        var (response, body) = await BookAsync(api, _factory.OperatorToken, unit, sales, slots,
            $"desk-{Guid.NewGuid():N}@example.com");
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal(sales, body.GetProperty("ownerId").GetGuid());
        Assert.Equal("confirmed", body.GetProperty("status").GetString());

        // The day it was booked for, read back the way the calendar reads it.
        var day = DateTimeOffset.Parse(body.GetProperty("startsAt").GetString()!).UtcDateTime.Date;
        var range = $"/api/admin/appointments?from={day.AddDays(-1):yyyy-MM-dd}&to={day.AddDays(1):yyyy-MM-dd}";

        var asAdmin = await (await api.GetAsync($"{range}&brokerId={sales}", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(id, Ids(asAdmin));

        var asBroker = await (await api.GetAsync(range, _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Contains(id, Ids(asBroker));
    }

    [Fact]
    public async Task A_broker_cannot_book_on_a_colleagues_diary()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var slots = await SlotsAsync(api, unit);
        var manager = await MeAsync(api, _factory.ManagerToken);

        var response = await api.PostAsync("/api/admin/appointments", new
        {
            propertyId = unit, brokerId = manager, name = "Desk Visitor", email = "colleague@example.com",
            startsAt = slots[0]
        }, _factory.SalesToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_broker_books_their_own_diary()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var slots = await SlotsAsync(api, unit);
        var me = await MeAsync(api, _factory.SalesToken);

        var (response, body) = await BookAsync(api, _factory.SalesToken, unit, null, slots,
            $"own-{Guid.NewGuid():N}@example.com");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(me, body.GetProperty("ownerId").GetGuid());
    }

    [Fact]
    public async Task A_time_off_the_offered_grid_is_refused_as_a_field_error()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);

        var response = await api.PostAsync("/api/admin/appointments", new
        {
            propertyId = unit, name = "Desk Visitor", email = "offgrid@example.com",
            startsAt = DateTimeOffset.UtcNow.AddDays(3).ToString("O")
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.BodyAsync()).GetProperty("errors").TryGetProperty("startsAt", out _));
    }

    [Fact]
    public async Task A_slot_that_is_already_booked_is_refused_with_the_next_openings()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var slots = await SlotsAsync(api, unit);

        var (first, booked) = await BookAsync(api, _factory.OperatorToken, unit, null, slots,
            $"first-{Guid.NewGuid():N}@example.com");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await api.PostAsync("/api/admin/appointments", new
        {
            propertyId = unit, name = "Desk Visitor", email = $"second-{Guid.NewGuid():N}@example.com",
            startsAt = booked.GetProperty("startsAt").GetString()
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.True((await second.BodyAsync()).TryGetProperty("alternatives", out var alternatives));
        Assert.NotEqual(0, alternatives.GetArrayLength());
    }

    [Fact]
    public async Task A_unit_from_another_workspace_is_refused()
    {
        using var api = new Api(_factory);

        var response = await api.PostAsync("/api/admin/appointments", new
        {
            propertyId = Guid.NewGuid(), name = "Desk Visitor", email = "nouns@example.com",
            startsAt = DateTimeOffset.UtcNow.AddDays(3).ToString("O")
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.BodyAsync()).GetProperty("errors").TryGetProperty("propertyId", out _));
    }

    private static List<Guid> Ids(JsonElement calendar) =>
        calendar.GetProperty("days").EnumerateArray()
            .SelectMany(day => day.GetProperty("appointments").EnumerateArray())
            .Select(appointment => appointment.GetProperty("id").GetGuid())
            .ToList();
}
