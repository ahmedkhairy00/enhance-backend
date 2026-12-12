using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The owner's flats and the appointments on them, over HTTP.
///
/// The rules live in the ownership services and are already covered there. What these tests hold is the wiring: that
/// the owner's door is the only way in to his own file, that a company cannot read a flat it holds no appointment to,
/// and that an appointment that was declined or withdrawn leaves nothing to read at all.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OwnerUnitTests
{
    private readonly ApiFactory _factory;

    public OwnerUnitTests(ApiFactory factory) => _factory = factory;

    private async Task<(string Token, Guid Id)> NewOwnerAsync(bool verified)
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var created = await api.PostAsync("/api/owner/auth/signup", new
        {
            fullName = $"Owner {tag}",
            email = $"owner-{tag}@alpha.local",
            phone = "+201000000002",
            password = "Owner!Pass1"
        });
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());

        var body = await created.BodyAsync();
        var id = body.GetProperty("owner").GetProperty("id").GetGuid();

        if (verified) await SetOwnerStatusAsync(id, OwnerVerificationStatus.Verified);

        return (body.GetProperty("token").GetString()!, id);
    }

    private async Task SetOwnerStatusAsync(Guid ownerId, OwnerVerificationStatus status)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var owner = await db.OwnerAccounts.IgnoreQueryFilters().FirstAsync(o => o.Id == ownerId);
        owner.Status = status;
        await db.SaveChangesAsync();
    }

    /// <summary>A company may only be appointed once the platform has checked its licence, so the test checks one.</summary>
    private async Task LicenceAlphaAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tenant = await db.Tenants.IgnoreQueryFilters().FirstAsync(t => t.Id == _factory.AlphaTenantId);
        tenant.LicenceNumber = "LIC-0001";
        tenant.LicenceAuthority = "Test Authority";
        tenant.LicenceVerifiedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    private static object UnitBody(string tag) => new
    {
        projectName = $"Project {tag}",
        building = "A",
        unitNumber = $"12{tag}",
        city = "Cairo",
        district = "New Cairo",
        areaSqm = 140.5,
        floor = 3,
        bedrooms = 3,
        bathrooms = 2,
        type = "Apartment",
        askingPrice = 4_250_000m
    };

    /// <summary>The market's own day, which is the day the appointment clock reads.</summary>
    private static DateOnly CairoToday()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    private static object AskBody(DateOnly start, DateOnly end) => new
    {
        mode = "Shared",
        start,
        end,
        commissionPercent = 2.5m,
        leadSplitPercent = 50m
    };

    [Fact]
    public async Task An_owner_registers_a_flat_and_reads_it_back()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync(verified: true);
        var tag = Guid.NewGuid().ToString("N")[..6];

        var created = await api.PostAsync("/api/owner/units", UnitBody(tag), token);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var unit = await created.BodyAsync();
        var unitId = unit.GetProperty("id").GetGuid();
        Assert.Equal(4_250_000m, unit.GetProperty("askingPrice").GetDecimal());
        Assert.Equal("EGP", unit.GetProperty("currency").GetString());

        var list = await api.GetAsync("/api/owner/units", token);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var rows = await list.BodyAsync();
        Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("id").GetGuid() == unitId);

        var one = await api.GetAsync($"/api/owner/units/{unitId}", token);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(unitId, (await one.BodyAsync()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task An_unverified_owner_cannot_register_a_flat()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync(verified: false);

        var refused = await api.PostAsync("/api/owner/units", UnitBody(Guid.NewGuid().ToString("N")[..6]), token);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task Registering_his_own_flat_twice_answers_with_a_sentence_about_his_file()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync(verified: true);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var body = UnitBody(tag);

        var first = await api.PostAsync("/api/owner/units", body, token);
        Assert.True(first.IsSuccessStatusCode, await first.TextAsync());

        var second = await api.PostAsync("/api/owner/units", body, token);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        var detail = (await second.BodyAsync()).GetProperty("detail").GetString()!;
        Assert.Contains("already in your file", detail);
    }

    [Fact]
    public async Task A_company_sees_no_unit_without_a_live_appointment()
    {
        using var api = new Api(_factory);
        var (token, _) = await NewOwnerAsync(verified: true);
        var created = await api.PostAsync("/api/owner/units", UnitBody(Guid.NewGuid().ToString("N")[..6]), token);
        var unitId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var read = await api.GetAsync($"/api/units/{unitId}", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    [Fact]
    public async Task A_company_asks_the_owner_approves_and_then_the_flat_is_readable()
    {
        using var api = new Api(_factory);
        await LicenceAlphaAsync();
        var (token, _) = await NewOwnerAsync(verified: true);
        var created = await api.PostAsync("/api/owner/units", UnitBody(Guid.NewGuid().ToString("N")[..6]), token);
        var unitId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var today = CairoToday();
        var asked = await api.PostAsync($"/api/units/{unitId}/appointments",
            AskBody(today, today.AddMonths(1)), _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.True(asked.IsSuccessStatusCode, await asked.TextAsync());
        var appointmentId = (await asked.BodyAsync()).GetProperty("id").GetGuid();

        // The owner sees the request with the company's name and licence state on it.
        var mine = await api.GetAsync("/api/owner/appointments", token);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var row = Assert.Single((await mine.BodyAsync()).EnumerateArray()
            .Where(r => r.GetProperty("id").GetGuid() == appointmentId));
        Assert.True(row.GetProperty("companyIsLicensed").GetBoolean());
        Assert.Equal("AwaitingOwnerApproval", row.GetProperty("status").GetString());

        var approved = await api.PostAsync($"/api/owner/appointments/{appointmentId}/approve", new { note = "ok" }, token);
        Assert.True(approved.IsSuccessStatusCode, await approved.TextAsync());

        var read = await api.GetAsync($"/api/units/{unitId}", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(4_250_000m, (await read.BodyAsync()).GetProperty("askingPrice").GetDecimal());
    }

    [Fact]
    public async Task A_withdrawn_appointment_leaves_nothing_to_read()
    {
        using var api = new Api(_factory);
        await LicenceAlphaAsync();
        var (token, _) = await NewOwnerAsync(verified: true);
        var created = await api.PostAsync("/api/owner/units", UnitBody(Guid.NewGuid().ToString("N")[..6]), token);
        var unitId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var today = CairoToday();
        var asked = await api.PostAsync($"/api/units/{unitId}/appointments",
            AskBody(today, today.AddMonths(1)), _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        var appointmentId = (await asked.BodyAsync()).GetProperty("id").GetGuid();
        await api.PostAsync($"/api/owner/appointments/{appointmentId}/approve", new { note = "ok" }, token);

        var withdrawn = await api.DeleteAsync($"/api/appointments/{appointmentId}", _factory.AlphaAdminToken,
            ApiFactory.AlphaSlug);
        Assert.True(withdrawn.IsSuccessStatusCode, await withdrawn.TextAsync());

        var read = await api.GetAsync($"/api/units/{unitId}", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }

    [Fact]
    public async Task Another_owner_cannot_decide_on_an_appointment_that_is_not_his()
    {
        using var api = new Api(_factory);
        await LicenceAlphaAsync();
        var (token, _) = await NewOwnerAsync(verified: true);
        var (strangerToken, _) = await NewOwnerAsync(verified: true);
        var created = await api.PostAsync("/api/owner/units", UnitBody(Guid.NewGuid().ToString("N")[..6]), token);
        var unitId = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var today = CairoToday();
        var asked = await api.PostAsync($"/api/units/{unitId}/appointments",
            AskBody(today, today.AddMonths(1)), _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        var appointmentId = (await asked.BodyAsync()).GetProperty("id").GetGuid();

        var refused = await api.PostAsync($"/api/owner/appointments/{appointmentId}/approve", new { note = "mine" },
            strangerToken);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);

        // And the flat is still not readable by the company, because nothing was approved.
        var read = await api.GetAsync($"/api/units/{unitId}", _factory.AlphaAdminToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
    }
}
