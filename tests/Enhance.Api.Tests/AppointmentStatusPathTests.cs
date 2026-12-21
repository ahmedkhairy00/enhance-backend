using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The status of an appointment is written at /api/admin/viewings/{id}/status. This path used to answer a bare routing
/// 404, and a caller who took that as "the row is missing" went looking for an appointment that was on the calendar all
/// along. A refusal that names the wrong cause is worse than a bare one, so the path says which path it is.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AppointmentStatusPathTests
{
    private readonly ApiFactory _factory;

    public AppointmentStatusPathTests(ApiFactory factory) => _factory = factory;

    private async Task<Guid> ABookedAppointmentAsync(Api api)
    {
        var unit = (await (await api.GetAsync("/api/properties?pageSize=1", slug: ApiFactory.AlphaSlug))
            .BodyAsync()).GetProperty("items")[0].GetProperty("id").GetGuid();
        var slots = (await (await api.GetAsync($"/api/viewings/availability?propertyId={unit}&days=14",
            slug: ApiFactory.AlphaSlug)).BodyAsync()).GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .Take(30).ToList();

        foreach (var slot in slots)
        {
            var attempt = await api.PostAsync("/api/admin/appointments", new
            {
                propertyId = unit, name = "Path Visitor", email = $"path-{Guid.NewGuid():N}@example.com",
                phone = "+201124861015", startsAt = slot
            }, _factory.OperatorToken, ApiFactory.AlphaSlug);
            if (attempt.StatusCode == HttpStatusCode.Conflict) continue;
            Assert.True(attempt.IsSuccessStatusCode, await attempt.TextAsync());
            return (await attempt.BodyAsync()).GetProperty("id").GetGuid();
        }
        throw new InvalidOperationException("The suite could not book an appointment to ask about.");
    }

    [Fact]
    public async Task The_wrong_path_names_the_path_that_writes_the_status()
    {
        using var api = new Api(_factory);
        var id = await ABookedAppointmentAsync(api);

        var wrong = await api.PatchAsync($"/api/admin/appointments/{id}/status", new { status = "cancelled" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var body = await wrong.BodyAsync();
        var detail = body.GetProperty("detail").GetString()!;
        Assert.Contains($"/api/admin/viewings/{id}/status", detail);

        // And the path it names does the work.
        var right = await api.PatchAsync($"/api/admin/viewings/{id}/status", new { status = "cancelled" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.True(right.StatusCode == HttpStatusCode.OK, await right.TextAsync());
    }

    [Fact]
    public async Task A_row_that_is_not_there_is_still_said_to_be_missing()
    {
        using var api = new Api(_factory);
        var wrong = await api.PatchAsync($"/api/admin/appointments/{Guid.NewGuid()}/status", new { status = "cancelled" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        Assert.Contains("not on the calendar", (await wrong.BodyAsync()).GetProperty("detail").GetString());
    }
}
