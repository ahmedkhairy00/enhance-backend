using System.Net;
using System.Text;
using System.Text.Json;
using Enhance.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The ceiling on the two anonymous writes.
///
/// <para>The traffic that found this hole wrote twenty bookings in 29.4 seconds from twenty distinct addresses, each
/// one a real appointment and a real notification. The per-minute, per-address ceiling never saw it: no minute held
/// more than one request from any one of those addresses, and a burst paced at the endpoint's own latency - forty-one
/// a minute - would not have tripped a thirty-a-minute number either. These hold the replacement: one ceiling for
/// both public writes, counted per source, sliding so a boundary cannot be spent twice, and low enough that a slow
/// trickle meets it.</para>
///
/// <para>They build their own host with the shipped number, because the suite's shared host lifts the public ceilings
/// - every request in the suite arrives from one address, and a ceiling that counts addresses would be spent by the
/// suite itself rather than by the thing under test.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PublicWriteCeilingTests : IDisposable
{
    /// <summary>The shipped number, stated here so a change to it has to change this test too.</summary>
    private const int Ceiling = 12;

    private readonly ApiFactory _factory;

    /// <summary>Every address this test booked with, so the diary it filled is handed back when the test ends.</summary>
    private readonly List<string> _booked = new();

    public PublicWriteCeilingTests(ApiFactory factory) => _factory = factory;

    /// <summary>
    /// The suite shares one workspace and one diary. A ceiling test writes a dozen appointments to prove where the
    /// line is, and leaving them behind would answer later tests' questions about who is free and who is loaded, so
    /// they go when this test does.
    /// </summary>
    public void Dispose()
    {
        if (_booked.Count == 0) return;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Leads.RemoveRange(db.Leads.Where(lead => _booked.Contains(lead.Email)));
        db.Viewings.RemoveRange(db.Viewings.Where(viewing => _booked.Contains(viewing.Email)));
        db.SaveChanges();
    }

    private WebApplicationFactory<Program> Host() =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:PublicWritesPerTenMinutes"] = Ceiling.ToString()
            })));

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        // A browser reaches a workspace on its own address and the front sends X-Tenant on every call. A read may
        // take its workspace from the address; a write names it in the header, so both go out here.
        request.Headers.Host = $"{ApiFactory.AlphaSlug}.runasp.net";
        request.Headers.Add("X-Tenant", ApiFactory.AlphaSlug);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return await client.SendAsync(request);
    }

    private static async Task<Guid> PublishedUnitAsync(HttpClient client)
    {
        var response = await SendAsync(client, HttpMethod.Get, "/api/properties?pageSize=1");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid();
    }

    /// <summary>The hours the picker is offering right now, so a booking in this test is refused for the ceiling
    /// rather than for a slot somebody else already took.</summary>
    private static async Task<List<string>> FreeSlotsAsync(HttpClient client, Guid propertyId)
    {
        var response = await SendAsync(client, HttpMethod.Get,
            $"/api/viewings/availability?propertyId={propertyId}&days=14");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("slots").EnumerateArray()
            .Where(slot => slot.GetProperty("available").GetBoolean())
            .Select(slot => slot.GetProperty("startsAt").GetString()!)
            .ToList();
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient client, Guid propertyId, string startsAt,
        string email) =>
        SendAsync(client, HttpMethod.Post, "/api/viewings", new
        {
            propertyId,
            name = "Ceiling Tester",
            email,
            phone = "+201124861015",
            startsAt,
            notes = (string?)null,
            company = (string?)null
        });

    private string Email(string tag, int index)
    {
        var address = $"ceiling-{tag}-{index}-{Guid.NewGuid():N}@example.com";
        _booked.Add(address);
        return address;
    }

    /// <summary>Twenty bookings from one source, one after another, and what each one answered.</summary>
    private async Task<List<(HttpResponseMessage Response, string Email, string Slot)>> BurstAsync(
        HttpClient client, Guid propertyId, string tag, int count)
    {
        var slots = await FreeSlotsAsync(client, propertyId);
        Assert.True(slots.Count >= count, $"The picker offers {slots.Count} hours, which is fewer than the {count} this test books.");

        var answers = new List<(HttpResponseMessage, string, string)>();
        for (var index = 0; index < count; index++)
        {
            var email = Email(tag, index);
            answers.Add((await BookAsync(client, propertyId, slots[index], email), email, slots[index]));
        }
        return answers;
    }

    [Fact]
    public async Task An_ordinary_visitor_booking_twice_is_not_touched()
    {
        using var host = Host();
        using var client = host.CreateClient();
        var propertyId = await PublishedUnitAsync(client);
        var slots = await FreeSlotsAsync(client, propertyId);
        Assert.True(slots.Count >= 2);

        var first = await BookAsync(client, propertyId, slots[0], Email("ordinary-a", 0));
        Assert.True(first.StatusCode == HttpStatusCode.Created, await first.Content.ReadAsStringAsync());

        // Two seconds later, which is how a person books a second unit rather than how a script does.
        await Task.Delay(TimeSpan.FromSeconds(2));
        var second = await BookAsync(client, propertyId, slots[1], Email("ordinary-b", 1));
        Assert.True(second.StatusCode == HttpStatusCode.Created, await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_twentieth_booking_from_one_source_inside_the_window_is_refused_and_the_refusal_is_readable()
    {
        using var host = Host();
        using var client = host.CreateClient();
        var propertyId = await PublishedUnitAsync(client);
        var answers = await BurstAsync(client, propertyId, "burst", 20);

        // Everything up to the ceiling is a real booking; the twentieth is not.
        foreach (var answer in answers.Take(Ceiling))
            Assert.True(answer.Response.StatusCode == HttpStatusCode.Created,
                $"Booking {answers.IndexOf(answer) + 1} answered {(int)answer.Response.StatusCode} inside the ceiling: " +
                await answer.Response.Content.ReadAsStringAsync());

        var refused = answers[19].Response;
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);

        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.Equal(429, problem.RootElement.GetProperty("status").GetInt32());
        var detail = problem.RootElement.GetProperty("detail").GetString() ?? string.Empty;
        // A buyer can read this and act on it: how long, in words, and no code to look up.
        Assert.Contains("try again", detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("minute", detail, StringComparison.OrdinalIgnoreCase);

        // The header and the sentence agree, so a screen that shows one and a client that reads the other say the same.
        Assert.True(refused.Headers.TryGetValues("Retry-After", out var values), "The refusal carried no Retry-After.");
        Assert.True(int.TryParse(values!.First(), out var seconds) && seconds > 0,
            $"Retry-After was '{values!.First()}', which a client cannot act on.");
    }

    [Fact]
    public async Task A_refusal_leaves_the_bookings_it_accepted_exactly_where_they_were()
    {
        using var host = Host();
        using var client = host.CreateClient();
        var propertyId = await PublishedUnitAsync(client);
        var answers = await BurstAsync(client, propertyId, "kept", 20);

        // A limiter that answers 500, or that rolls back what it already took, is worse than no limiter: the visitor
        // is told the form failed while the appointment they already made has vanished from the diary.
        Assert.DoesNotContain(answers, answer => (int)answer.Response.StatusCode >= 500);

        var accepted = new List<Guid>();
        var acceptedEmails = new List<string>();
        foreach (var answer in answers.Where(a => a.Response.StatusCode == HttpStatusCode.Created))
        {
            using var body = JsonDocument.Parse(await answer.Response.Content.ReadAsStringAsync());
            accepted.Add(body.RootElement.GetProperty("id").GetGuid());
            acceptedEmails.Add(answer.Email);
        }
        Assert.Equal(Ceiling, accepted.Count);
        Assert.Equal(accepted.Count, accepted.Distinct().Count());

        // Every accepted booking is still in the diary, once, and the refused ones left nothing behind.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.Viewings.AsNoTracking()
            .Where(viewing => acceptedEmails.Contains(viewing.Email))
            .Select(viewing => viewing.Id)
            .ToListAsync();
        Assert.Equal(accepted.Count, rows.Count);
        Assert.Equal(accepted.OrderBy(id => id), rows.OrderBy(id => id));

        var refusedEmails = answers.Where(a => a.Response.StatusCode != HttpStatusCode.Created)
            .Select(a => a.Email).ToList();
        Assert.NotEmpty(refusedEmails);
        Assert.False(await db.Viewings.AsNoTracking().AnyAsync(viewing => refusedEmails.Contains(viewing.Email)),
            "A refused booking left a row behind.");
    }
}
