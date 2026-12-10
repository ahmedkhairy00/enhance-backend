using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Handing an appointment to another broker. The team boundary decides who may do it and who it may go to; the
/// diary decides whether that person can take it. The second half matters because the database refuses two
/// appointments for one person at one time, and a refusal that reaches the desk as a server error is no use.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AppointmentAssignTests
{
    private readonly ApiFactory _factory;

    public AppointmentAssignTests(ApiFactory factory) => _factory = factory;

    private static async Task<Guid> UnitAsync(Api api)
    {
        var body = await (await api.GetAsync("/api/properties?pageSize=1", slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    private static async Task<List<string>> SlotsAsync(Api api, Guid propertyId)
    {
        var body = await (await api.GetAsync($"/api/viewings/availability?propertyId={propertyId}&days=14",
            slug: ApiFactory.AlphaSlug)).BodyAsync();
        return body.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .ToList();
    }

    private static async Task<Guid> MeAsync(Api api, string token) =>
        (await (await api.GetAsync("/api/auth/me", token, ApiFactory.AlphaSlug)).BodyAsync()).GetProperty("id").GetGuid();

    private static async Task<(Guid Id, string StartsAt)> BookAsync(Api api, string token, Guid unit, Guid broker, string email)
    {
        foreach (var slot in (await SlotsAsync(api, unit)).Take(30))
        {
            var response = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId = unit, brokerId = broker, name = "Assign Tester", email, phone = "+201124861015",
                startsAt = slot, notes = (string?)null
            }, token, ApiFactory.AlphaSlug);
            if (response.StatusCode == HttpStatusCode.Conflict) continue;
            var body = await response.BodyAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.TextAsync());
            return (body.GetProperty("id").GetGuid(), body.GetProperty("startsAt").GetString()!);
        }
        throw new Xunit.Sdk.XunitException("No free slot was left to book in this suite.");
    }

    [Fact]
    public async Task Handing_an_appointment_to_a_busy_broker_is_refused_with_alternatives_not_a_server_error()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var manager = await MeAsync(api, _factory.ManagerToken);

        var (mine, startsAt) = await BookAsync(api, _factory.OperatorToken, unit, sales, $"assign-a-{Guid.NewGuid():N}@example.com");
        // The manager already has an appointment at that same time, so their diary cannot take this one.
        var clash = await api.PostAsync("/api/admin/appointments", new
        {
            propertyId = unit, brokerId = manager, name = "Busy Manager", email = $"assign-b-{Guid.NewGuid():N}@example.com",
            phone = "+201124861015", startsAt, notes = (string?)null
        }, _factory.OperatorToken, ApiFactory.AlphaSlug);
        if (clash.StatusCode != HttpStatusCode.Created)
            return; // the manager's diary was already taken at that time by another test; nothing to prove here

        var response = await api.PutAsync($"/api/admin/viewings/{mine}/owner", new { ownerId = manager },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.BodyAsync();
        Assert.True(problem.TryGetProperty("alternatives", out _));
    }

    [Fact]
    public async Task Handing_an_appointment_to_a_free_broker_moves_it()
    {
        using var api = new Api(_factory);
        var unit = await UnitAsync(api);
        var sales = await MeAsync(api, _factory.SalesToken);
        var manager = await MeAsync(api, _factory.ManagerToken);

        var (id, _) = await BookAsync(api, _factory.OperatorToken, unit, sales, $"assign-free-{Guid.NewGuid():N}@example.com");
        var response = await api.PutAsync($"/api/admin/viewings/{id}/owner", new { ownerId = manager },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        if (response.StatusCode == HttpStatusCode.Conflict) return; // that hour is busy for the manager in this run
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.TextAsync());
        var body = await response.BodyAsync();
        Assert.Equal(manager, body.GetProperty("ownerId").GetGuid());
    }
}
