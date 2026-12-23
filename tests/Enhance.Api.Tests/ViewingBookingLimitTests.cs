using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The public booking form's ceilings. The route policy counts the address a request came from; these count the email
/// address on the form, which is the thing a booking is made for. Both halves matter: a burst has to be refused with a
/// reason a person can act on, and an ordinary visitor booking one viewing has to be let through - a ceiling that only
/// ever refuses is as broken as one that never does.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ViewingBookingLimitTests
{
    private readonly ApiFactory _factory;

    public ViewingBookingLimitTests(ApiFactory factory) => _factory = factory;

    private static async Task<(Guid Unit, List<string> Slots)> OfferAsync(Api api)
    {
        var body = await (await api.GetAsync("/api/properties?pageSize=1", slug: ApiFactory.AlphaSlug)).BodyAsync();
        var unit = body.GetProperty("items")[0].GetProperty("id").GetGuid();
        var availability = await (await api.GetAsync($"/api/viewings/availability?propertyId={unit}&days=14",
            slug: ApiFactory.AlphaSlug)).BodyAsync();
        var slots = availability.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .ToList();
        return (unit, slots);
    }

    /// <summary>Books the next slot the API accepts, and says whether that booking was the one that was refused.</summary>
    private static async Task<HttpResponseMessage> BookAsync(Api api, Guid unit, IReadOnlyList<string> slots,
        string email, string name)
    {
        HttpResponseMessage? last = null;
        foreach (var slot in slots.Take(40))
        {
            var attempt = await api.PostAsync("/api/viewings", new
            {
                propertyId = unit, name, email, phone = "+201124861015", startsAt = slot
            }, slug: ApiFactory.AlphaSlug);

            // A taken slot is not this test's subject; any other answer is the one to read.
            if (attempt.StatusCode == HttpStatusCode.Conflict) { last = attempt; continue; }
            return attempt;
        }
        Assert.NotNull(last);
        return last!;
    }

    [Fact]
    public async Task The_third_booking_from_one_email_in_one_workspace_is_refused_and_says_why()
    {
        using var api = new Api(_factory);
        var (unit, slots) = await OfferAsync(api);
        Assert.True(slots.Count >= 3, "The suite needs three offered slots to prove a ceiling of two.");

        var email = $"limit-{Guid.NewGuid():N}@example.com";

        var first = await BookAsync(api, unit, slots, email, "One Visitor");
        Assert.True(first.IsSuccessStatusCode, await first.TextAsync());

        var second = await BookAsync(api, unit, slots, email, "One Visitor");
        Assert.True(second.IsSuccessStatusCode, await second.TextAsync());

        // The workspace ceiling is two an hour, so the third attempt is refused rather than booked.
        var third = await BookAsync(api, unit, slots, email, "One Visitor");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        var body = await third.BodyAsync();
        Assert.Equal("viewing.too_many_bookings", body.GetProperty("errorCode").GetString());
        Assert.Equal("workspace", body.GetProperty("errorParams").GetProperty("ceiling").GetString());
        Assert.Contains("this workspace", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_ordinary_visitor_booking_once_is_not_refused()
    {
        using var api = new Api(_factory);
        var (unit, slots) = await OfferAsync(api);
        Assert.NotEmpty(slots);

        // A different email is a different person, and the ceiling spent by the test above is not theirs.
        var response = await BookAsync(api, unit, slots, $"ordinary-{Guid.NewGuid():N}@example.com", "Ordinary Visitor");
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, await response.TextAsync());
    }

    [Fact]
    public async Task A_refusal_writes_nothing_to_the_calendar()
    {
        using var api = new Api(_factory);
        var (unit, slots) = await OfferAsync(api);
        Assert.True(slots.Count >= 3);

        var email = $"nothing-{Guid.NewGuid():N}@example.com";
        await BookAsync(api, unit, slots, email, "Repeat Visitor");
        await BookAsync(api, unit, slots, email, "Repeat Visitor");
        var refused = await BookAsync(api, unit, slots, email, "Repeat Visitor");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);

        // Two bookings exist for that address, which is what the ceiling allows; the refused attempt added none.
        var calendar = await (await api.GetAsync("/api/admin/appointments", _factory.OperatorToken,
            ApiFactory.AlphaSlug)).BodyAsync();
        var mine = calendar.GetProperty("days").EnumerateArray()
            .SelectMany(day => day.GetProperty("appointments").EnumerateArray())
            .Count(row => row.TryGetProperty("email", out var value) && value.GetString() == email);
        Assert.Equal(2, mine);
    }
}
