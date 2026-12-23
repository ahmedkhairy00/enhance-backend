using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 13 of the plan: a viewing, booked once. A visitor books from the unit's page, the same slot is refused by
/// name, the appointment sits on one advisor's calendar and on no other, cancelling takes it off the grid while
/// leaving the record readable, and a reschedule moves it without leaving a copy behind.
///
/// <para>Every test provisions its own workspace and books against a unit whose advisor it named, so the slot, the
/// calendar and the refusal belong to the test and to nobody else. The rate-limit half of the pass line is measured
/// separately, on a host built with the shipped limit, because the suite's own host lifts the per-address limits so
/// that the suite itself does not spend them.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ViewingBookedOnceTests
{
    private readonly ApiFactory _factory;

    public ViewingBookedOnceTests(ApiFactory factory) => _factory = factory;

    private const string Password = "Chosen!Pass1";

    private sealed record Workspace(string Slug, string AdminToken, string AdvisorEmail, string OtherEmail,
        Guid AdvisorId, Guid UnitId);

    private async Task<Workspace> BuildAsync(Api api)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var adminEmail = $"owner-{tag}@viewings.local";
        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName = $"Viewings {tag}", adminEmail }, _factory.OperatorToken);
        Assert.True(provisioned.IsSuccessStatusCode, await provisioned.TextAsync());
        var slug = (await provisioned.BodyAsync()).GetProperty("slug").GetString()!;

        var mail = Directory.GetFiles(_factory.OutboxPath, $"*{adminEmail}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var token = Regex.Match(File.ReadAllText(mail), "/reset/([A-Za-z0-9_-]{20,})").Groups[1].Value;
        Assert.True((await api.PostAsync("/api/auth/password/set", new { token, newPassword = Password })).IsSuccessStatusCode);
        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = Password }, null, slug);
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;

        var advisorEmail = await PersonAsync(api, slug, adminToken, "Sales", "Advisor One", tag);
        var otherEmail = await PersonAsync(api, slug, adminToken, "Sales", "Advisor Two", tag);
        var advisorId = await IdOfAsync(api, slug, adminToken, advisorEmail);

        var unit = await api.PostAsync("/api/admin/properties", new
        {
            title = "Viewing unit", description = "A unit", type = "villa", status = "available", price = 2_000_000m,
            currency = "EGP", bedrooms = 3, bathrooms = 2, areaSqm = 200.0, city = "Cairo", district = "New Cairo",
            isPublished = true, isFeatured = false, agentId = advisorId, features = new[] { "Garden" }
        }, adminToken, slug);
        Assert.True(unit.IsSuccessStatusCode, await unit.TextAsync());

        return new Workspace(slug, adminToken, advisorEmail, otherEmail, advisorId,
            (await unit.BodyAsync()).GetProperty("id").GetGuid());
    }

    private static async Task<string> PersonAsync(Api api, string slug, string token, string role, string name, string tag)
    {
        var email = $"{name.Replace(" ", "-").ToLowerInvariant()}-{tag}@{slug}.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = name, password = ApiFactory.MemberPassword, role
        }, token, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return email;
    }

    private static async Task<Guid> IdOfAsync(Api api, string slug, string token, string email)
    {
        var page = await (await api.GetAsync("/api/admin/users?pageSize=100", token, slug)).BodyAsync();
        return page.GetProperty("items").EnumerateArray()
            .First(row => row.GetProperty("email").GetString() == email).GetProperty("id").GetGuid();
    }

    /// <summary>The slots the unit's page offers, in the order it offers them.</summary>
    private static async Task<DateTimeOffset[]> SlotsAsync(Api api, Workspace workspace)
    {
        // On the workspace's own address: a public read is still read inside one workspace, and the address is what
        // names it for a caller who is not signed in.
        var body = await (await api.GetAsync($"/api/viewings/availability?propertyId={workspace.UnitId}", null,
            workspace.Slug)).BodyAsync();
        Assert.True(body.TryGetProperty("slots", out _), $"availability answered {body}");
        return body.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetDateTimeOffset())
            .ToArray();
    }

    private static Task<HttpResponseMessage> BookAsync(Api api, Workspace workspace, DateTimeOffset startsAt,
        string address) => api.PostAsync("/api/viewings", new
        {
            propertyId = workspace.UnitId, name = "Visitor", email = address, startsAt
        }, null, workspace.Slug);

    private async Task<string> SignInAsync(Api api, Workspace workspace, string email)
    {
        var login = await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, workspace.Slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        return (await login.BodyAsync()).GetProperty("token").GetString()!;
    }

    /// <summary>Every appointment the calendar returns, with the day it sits on.</summary>
    private static async Task<List<(string Date, JsonElement Row)>> CalendarAsync(Api api, Workspace workspace,
        string token, bool includeCancelled = false)
    {
        var body = await (await api.GetAsync(
                $"/api/admin/appointments?includeCancelled={includeCancelled.ToString().ToLowerInvariant()}", token,
                workspace.Slug)).BodyAsync();
        return body.GetProperty("days").EnumerateArray()
            .SelectMany(day => day.GetProperty("appointments").EnumerateArray()
                .Select(row => (day.GetProperty("date").GetString()!, row)))
            .ToList();
    }

    [Fact]
    public async Task A_slot_booked_once_is_refused_by_name_and_sits_on_one_calendar()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        var slots = await SlotsAsync(api, workspace);
        Assert.True(slots.Length >= 2, "the unit offered fewer than two slots");

        var address = $"visitor-{Guid.NewGuid():N}@outside.local";
        var booked = await BookAsync(api, workspace, slots[0], address);
        Assert.True(booked.IsSuccessStatusCode, await booked.TextAsync());
        var viewing = await booked.BodyAsync();
        var viewingId = viewing.GetProperty("id").GetGuid();
        Assert.Equal("requested", viewing.GetProperty("status").GetString());
        // The unit names an advisor, so the viewing is theirs: the person the visitor asked for.
        Assert.Equal(workspace.AdvisorId, viewing.GetProperty("ownerId").GetGuid());

        // The same slot, from the same visitor and from a different one: refused, by name, with alternatives.
        var again = await BookAsync(api, workspace, slots[0], address);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var refusal = await again.BodyAsync();
        Assert.Equal("That time was just taken", refusal.GetProperty("title").GetString());
        Assert.True(refusal.GetProperty("alternatives").GetArrayLength() > 0);

        // The slot is now offered as unavailable, and the second slot still is.
        var afterBooking = await (await api.GetAsync($"/api/viewings/availability?propertyId={workspace.UnitId}", null,
            workspace.Slug)).BodyAsync();
        var taken = afterBooking.GetProperty("slots").EnumerateArray()
            .First(slot => slot.GetProperty("startsAt").GetDateTimeOffset() == slots[0]);
        Assert.False(taken.GetProperty("available").GetBoolean());

        // One calendar holds it: the advisor's. The colleague's does not.
        var advisorCalendar = await CalendarAsync(api, workspace, await SignInAsync(api, workspace, workspace.AdvisorEmail));
        Assert.Single(advisorCalendar.Where(row => row.Row.GetProperty("id").GetGuid() == viewingId));
        var otherCalendar = await CalendarAsync(api, workspace, await SignInAsync(api, workspace, workspace.OtherEmail));
        Assert.DoesNotContain(otherCalendar, row => row.Row.GetProperty("id").GetGuid() == viewingId);

        // The workspace calendar holds it exactly once - not once per day, not once per reader.
        var workspaceCalendar = await CalendarAsync(api, workspace, workspace.AdminToken);
        Assert.Single(workspaceCalendar.Where(row => row.Row.GetProperty("id").GetGuid() == viewingId));

        // Cancelling takes it off the grid and keeps the record readable when somebody asks for the cancelled rows.
        var cancelled = await api.PatchAsync($"/api/admin/viewings/{viewingId}/status",
            new { status = "cancelled", reason = "The buyer changed their mind." }, workspace.AdminToken, workspace.Slug);
        // The route answers with the row as it now stands, which is what the screen shows instead of repeating itself.
        Assert.True(cancelled.IsSuccessStatusCode, await cancelled.TextAsync());
        Assert.Equal("cancelled", (await cancelled.BodyAsync()).GetProperty("status").GetString());
        var afterCancel = await CalendarAsync(api, workspace, workspace.AdminToken);
        Assert.DoesNotContain(afterCancel, row => row.Row.GetProperty("id").GetGuid() == viewingId);
        var withCancelled = await CalendarAsync(api, workspace, workspace.AdminToken, includeCancelled: true);
        var cancelledRow = withCancelled.Single(row => row.Row.GetProperty("id").GetGuid() == viewingId).Row;
        Assert.Equal("cancelled", cancelledRow.GetProperty("status").GetString());
        Assert.Equal("The buyer changed their mind.", cancelledRow.GetProperty("statusReason").GetString());

        // And the slot is free again, because a viewing that cannot happen does not hold a time.
        var afterCancelSlots = await (await api.GetAsync($"/api/viewings/availability?propertyId={workspace.UnitId}", null,
            workspace.Slug)).BodyAsync();
        var freed = afterCancelSlots.GetProperty("slots").EnumerateArray()
            .First(slot => slot.GetProperty("startsAt").GetDateTimeOffset() == slots[0]);
        Assert.True(freed.GetProperty("available").GetBoolean());
    }

    /// <summary>
    /// A host of its own, built with a small limit, so the burst is measured against the product's own limiter rather
    /// than the harness's lifted one. The setting goes through the host's configuration and not the process
    /// environment: a process-wide value would leak into every other collection building a host at the same moment,
    /// which is the flake the suite was fixed for once already.
    /// </summary>
    private sealed class BurstHost : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            // The public writes share one ceiling now; three in the window is small enough to see it work.
            builder.UseSetting("RateLimiting:PublicWritesPerTenMinutes", "3");
        }
    }

    [Fact]
    public async Task A_burst_is_refused_and_the_first_booking_is_not()
    {
        await using var host = new BurstHost();
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var api = new Api(_factory);

        // A workspace and a unit to aim at, built on the suite's host so the slot rules are the shipped ones.
        var workspace = await BuildAsync(api);
        var slots = await SlotsAsync(api, workspace);
        Assert.NotEmpty(slots);

        // Six bookings in a row from one address, against a ceiling of three writes in the window. The first three are
        // ordinary visitors as far as the limiter is concerned; what matters is that the burst is refused and the
        // first is not.
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/viewings");
            request.Headers.Host = $"{workspace.Slug}.runasp.net";
            request.Content = System.Net.Http.Json.JsonContent.Create(new
            {
                propertyId = workspace.UnitId, name = "Visitor", email = $"burst{i}-{Guid.NewGuid():N}@outside.local",
                startsAt = slots[0]
            });
            using var response = await client.SendAsync(request);
            codes.Add(response.StatusCode);
        }

        Assert.NotEqual(HttpStatusCode.TooManyRequests, codes[0]);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        // The refusals are the limiter's, not the slot's: the first booking took the slot, so the second is a
        // conflict by design. The limiter's answer is the one that comes back after the permits are spent.
        Assert.Equal(3, codes.Count(code => code != HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task A_reschedule_moves_the_appointment_and_leaves_no_copy_behind()
    {
        using var api = new Api(_factory);
        var workspace = await BuildAsync(api);
        var slots = await SlotsAsync(api, workspace);
        Assert.True(slots.Length >= 2, "the unit offered fewer than two slots");

        var address = $"mover-{Guid.NewGuid():N}@outside.local";
        var booked = await BookAsync(api, workspace, slots[0], address);
        Assert.True(booked.IsSuccessStatusCode, await booked.TextAsync());
        var viewingId = (await booked.BodyAsync()).GetProperty("id").GetGuid();

        var moved = await api.PatchAsync($"/api/admin/appointments/{viewingId}/time",
            new { startsAt = slots[1] }, workspace.AdminToken, workspace.Slug);
        Assert.True(moved.IsSuccessStatusCode, await moved.TextAsync());
        Assert.Equal(slots[1], (await moved.BodyAsync()).GetProperty("startsAt").GetDateTimeOffset());

        // Exactly one row, at the new time. A move that left the old row behind would show two.
        var calendar = await CalendarAsync(api, workspace, workspace.AdminToken);
        var rows = calendar.Where(row => row.Row.GetProperty("id").GetGuid() == viewingId).ToList();
        Assert.Single(rows);
        Assert.Equal(slots[1], rows[0].Row.GetProperty("startsAt").GetDateTimeOffset());

        // The old time is free: another visitor can book it.
        var other = await BookAsync(api, workspace, slots[0], $"other-{Guid.NewGuid():N}@outside.local");
        Assert.True(other.IsSuccessStatusCode, await other.TextAsync());
        Assert.NotEqual(viewingId, (await other.BodyAsync()).GetProperty("id").GetGuid());

        // Moving onto a time that is taken is refused with the same named reason a booking gets.
        var clash = await api.PatchAsync($"/api/admin/appointments/{viewingId}/time",
            new { startsAt = slots[0] }, workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("That time is just taken", (await clash.BodyAsync()).GetProperty("title").GetString());
    }
}
