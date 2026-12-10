using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Whose appointments a person may see, asked over HTTP the way the screens ask it. The switch is the ordinary
/// component permission, so the same grant that opens the team calendar has to open the viewings list and the sales
/// desk too: a privilege that only one screen honours is a privilege with a way around it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AppointmentScopeTests
{
    private const string Component = "admin.appointments.all";

    private readonly ApiFactory _factory;

    public AppointmentScopeTests(ApiFactory factory) => _factory = factory;

    /// <summary>An appointment three days out, written straight to the database so the test does not race a slot.</summary>
    private async Task<Guid> SeedAppointmentAsync(Guid? ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var property = await db.Properties.AsNoTracking().FirstAsync(p => p.TenantId == _factory.AlphaTenantId);

        var viewing = new Viewing
        {
            TenantId = _factory.AlphaTenantId,
            PropertyId = property.Id,
            Name = "Scope Visitor",
            Email = $"scope-{Guid.NewGuid():N}@example.com",
            StartsAt = DateTimeOffset.UtcNow.AddDays(3),
            DurationMinutes = 60,
            Status = ViewingStatus.Requested,
            OwnerId = ownerId
        };
        db.Viewings.Add(viewing);
        await db.SaveChangesAsync();
        return viewing.Id;
    }

    private static string Range()
    {
        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)).ToString("yyyy-MM-dd");
        var to = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)).ToString("yyyy-MM-dd");
        return $"/api/admin/appointments?from={from}&to={to}";
    }

    private static async Task<Guid> MeAsync(Api api, string token)
    {
        var me = await api.GetAsync("/api/auth/me", token, ApiFactory.AlphaSlug);
        Assert.True(me.IsSuccessStatusCode, await me.TextAsync());
        return (await me.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>Every appointment id the calendar sent, across all of its days.</summary>
    private static List<Guid> Appointments(System.Text.Json.JsonElement body) =>
        body.GetProperty("days").EnumerateArray()
            .SelectMany(day => day.GetProperty("appointments").EnumerateArray())
            .Select(appointment => appointment.GetProperty("id").GetGuid())
            .ToList();

    [Fact]
    public async Task A_salesperson_reads_their_own_calendar_and_no_one_elses()
    {
        using var api = new Api(_factory);
        var mine = await MeAsync(api, _factory.SalesToken);
        var colleague = await MeAsync(api, _factory.ManagerToken);
        var ownAppointment = await SeedAppointmentAsync(mine);
        var colleaguesAppointment = await SeedAppointmentAsync(colleague);

        var response = await api.GetAsync(Range(), _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();

        Assert.False(body.GetProperty("canSeeEveryone").GetBoolean());
        Assert.Equal(mine, body.GetProperty("viewerId").GetGuid());
        Assert.Equal(mine, body.GetProperty("brokerId").GetGuid());

        var ids = Appointments(body);
        Assert.Contains(ownAppointment, ids);
        Assert.DoesNotContain(colleaguesAppointment, ids);

        // The roster is part of what the switch buys: without it a person does not learn who their colleagues are
        // or how busy they are.
        var brokers = body.GetProperty("brokers").EnumerateArray().ToList();
        Assert.Single(brokers);
        Assert.Equal(mine, brokers[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_salesperson_cannot_ask_for_a_colleagues_day()
    {
        using var api = new Api(_factory);
        var colleague = await MeAsync(api, _factory.ManagerToken);

        var response = await api.GetAsync($"{Range()}&brokerId={colleague}", _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("admin", await response.TextAsync());
    }

    [Fact]
    public async Task Granting_the_component_opens_the_team_calendar_and_the_viewings_list_with_it()
    {
        using var api = new Api(_factory);
        var mine = await MeAsync(api, _factory.SalesToken);
        var colleague = await MeAsync(api, _factory.ManagerToken);
        var ownAppointment = await SeedAppointmentAsync(mine);
        var colleaguesAppointment = await SeedAppointmentAsync(colleague);

        var granted = await api.PutAsync($"/api/admin/permissions/role/Sales/{Component}", new { isVisible = true },
            _factory.OperatorToken);
        Assert.True(granted.IsSuccessStatusCode, await granted.TextAsync());
        try
        {
            var calendar = await api.GetAsync(Range(), _factory.SalesToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, calendar.StatusCode);
            var body = await calendar.BodyAsync();
            Assert.True(body.GetProperty("canSeeEveryone").GetBoolean());
            // No broker named means the whole team. The API leaves the field out rather than sending null, so an
            // absent key is the answer and a screen must read it as "everyone".
            Assert.False(body.TryGetProperty("brokerId", out _));

            var ids = Appointments(body);
            Assert.Contains(ownAppointment, ids);
            Assert.Contains(colleaguesAppointment, ids);

            // The old list route answers to the same switch, so it is not a way around the calendar.
            var list = await api.GetAsync("/api/admin/viewings", _factory.SalesToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var listed = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
            Assert.Contains(ownAppointment, listed);
            Assert.Contains(colleaguesAppointment, listed);
        }
        finally
        {
            await api.DeleteAsync($"/api/admin/permissions/role/Sales/{Component}", _factory.OperatorToken);
        }

        // Withdrawn again, the same person is back to their own book.
        var after = await api.GetAsync(Range(), _factory.SalesToken, ApiFactory.AlphaSlug);
        Assert.False((await after.BodyAsync()).GetProperty("canSeeEveryone").GetBoolean());
    }

    [Fact]
    public async Task A_manager_holds_the_team_calendar_without_being_granted_anything()
    {
        using var api = new Api(_factory);

        var response = await api.GetAsync(Range(), _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.BodyAsync()).GetProperty("canSeeEveryone").GetBoolean());
    }

    [Fact]
    public async Task The_switch_says_off_for_a_broker_and_on_for_a_manager()
    {
        using var api = new Api(_factory);

        var sales = await (await api.GetAsync("/api/permissions/me", _factory.SalesToken, ApiFactory.AlphaSlug)).BodyAsync();
        var manager = await (await api.GetAsync("/api/permissions/me", _factory.ManagerToken, ApiFactory.AlphaSlug)).BodyAsync();

        Assert.False(State(sales, Component));
        Assert.True(State(manager, Component));
    }

    [Fact]
    public async Task A_customer_cannot_open_the_calendar()
    {
        using var api = new Api(_factory);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync(Range(), _factory.CustomerToken, ApiFactory.AlphaSlug)).StatusCode);
    }

    [Fact]
    public async Task A_range_beyond_the_limit_is_refused_with_an_answer_rather_than_a_shortened_calendar()
    {
        using var api = new Api(_factory);
        var from = new DateOnly(2026, 1, 1);
        var to = from.AddDays(120);

        var response = await api.GetAsync(
            $"/api/admin/appointments?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}",
            _factory.ManagerToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("62", await response.TextAsync());
    }

    [Fact]
    public async Task Reassigning_somebody_elses_appointment_asks_the_team_privilege_and_claiming_an_unowned_one_does_not()
    {
        using var api = new Api(_factory);
        var manager = await MeAsync(api, _factory.ManagerToken);
        var somebody = await MeAsync(api, _factory.OperatorToken);
        var somebodysAppointment = await SeedAppointmentAsync(somebody);
        var unowned = await SeedAppointmentAsync(null);

        var withdrawn = await api.PutAsync($"/api/admin/permissions/role/Manager/{Component}", new { isVisible = false },
            _factory.OperatorToken);
        Assert.True(withdrawn.IsSuccessStatusCode, await withdrawn.TextAsync());
        try
        {
            // An id seen before the access was withdrawn is not enough to make somebody else's appointment yours.
            var take = await api.PutAsync($"/api/admin/viewings/{somebodysAppointment}/owner", new { ownerId = manager },
                _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.Forbidden, take.StatusCode);

            var list = await api.GetAsync("/api/admin/viewings", _factory.ManagerToken, ApiFactory.AlphaSlug);
            var listed = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
            Assert.DoesNotContain(somebodysAppointment, listed);

            // Picking up work nobody owns is not the privilege: the appointment becomes theirs and shows up for them.
            var claim = await api.PutAsync($"/api/admin/viewings/{unowned}/owner", new { ownerId = manager },
                _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
            Assert.Equal(manager, (await claim.BodyAsync()).GetProperty("ownerId").GetGuid());
        }
        finally
        {
            await api.DeleteAsync($"/api/admin/permissions/role/Manager/{Component}", _factory.OperatorToken);
        }

        // Holding the switch again, the same manager hands the same appointment on, which is what the desk does.
        var handOn = await api.PutAsync($"/api/admin/viewings/{somebodysAppointment}/owner", new { ownerId = manager },
            _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, handOn.StatusCode);
        Assert.Equal(manager, (await handOn.BodyAsync()).GetProperty("ownerId").GetGuid());
    }

    private static bool State(System.Text.Json.JsonElement permissions, string key) =>
        permissions.GetProperty("components").EnumerateArray()
            .First(component => component.GetProperty("key").GetString() == key)
            .GetProperty("visible").GetBoolean();
    [Fact]
    public async Task A_settled_appointment_cannot_be_handed_to_somebody()
    {
        using var api = new Api(_factory);
        var manager = await MeAsync(api, _factory.ManagerToken);
        var appointment = await SeedAppointmentAsync(null);

        // Settled by the admin: cancelled before anybody picked it up.
        var settled = await api.PatchAsync($"/api/admin/viewings/{appointment}/status", new { status = "cancelled" },
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, settled.StatusCode);

        // Handing it on, and claiming it for themselves, are both refused: the work is not there to be done.
        var assign = await api.PutAsync($"/api/admin/viewings/{appointment}/owner", new { ownerId = manager },
            _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, assign.StatusCode);

        var claim = await api.PutAsync($"/api/admin/viewings/{appointment}/owner", new { ownerId = manager },
            _factory.ManagerToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.Conflict, claim.StatusCode);
    }
}