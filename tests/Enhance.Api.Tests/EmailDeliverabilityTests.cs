using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The half of deliverability that is code: the headers Gmail and Yahoo look for on a bulk unsubscribe, and the bounce
/// and complaint callbacks that stop the next campaign mailing an address that has already failed.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class EmailDeliverabilityTests
{
    private readonly ApiFactory _factory;

    public EmailDeliverabilityTests(ApiFactory factory) => _factory = factory;

    private static object[] Blocks() =>
        [new { type = "hero", title = "Kept for you", text = "The units we would show first" }];

    [Fact]
    public async Task A_campaign_email_carries_the_one_click_unsubscribe_headers()
    {
        using var api = new Api(_factory);
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Deliverability", subject = "A campaign that can be trusted", audience = "custom",
            customRecipients = "someone@example.com", blocks = Blocks()
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var address = $"headers-{Guid.NewGuid():N}@example.com";
        var test = await api.PostAsync($"/api/admin/campaigns/{id}/test", new { to = address }, _factory.OperatorToken);
        Assert.True(test.IsSuccessStatusCode, await test.TextAsync());

        var file = Directory.GetFiles(_factory.OutboxPath, $"*{address}*").Single();
        var text = File.ReadAllText(file);
        Assert.Contains("List-Unsubscribe:", text);
        Assert.Contains("List-Unsubscribe-Post: List-Unsubscribe=One-Click", text);
    }

    [Fact]
    public async Task A_bounce_marks_the_recipient_failed_and_suppresses_the_address()
    {
        using var api = new Api(_factory);
        var address = $"bounce-{Guid.NewGuid():N}@example.com";
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Bounce", subject = "A campaign that will bounce", audience = "custom",
            customRecipients = address, blocks = Blocks()
        }, _factory.OperatorToken);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var sent = await api.PostAsync($"/api/admin/campaigns/{id}/send", new { copyToMe = false }, _factory.OperatorToken);
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());

        // The send is queued, and a provider only reports a bounce after it has handed the message over, so the test
        // waits for the recipient row to exist and be sent before the callback arrives - the same order as real life.
        await WaitUntilSentAsync(api, id);

        var callback = await api.PostWithHeaderAsync("/api/public/email/events",
            new { type = "bounce", email = address, campaignId = id }, "X-Email-Event-Key", ApiFactory.EmailEventsKey);
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);

        var detail = await (await api.GetAsync($"/api/admin/campaigns/{id}", _factory.OperatorToken)).BodyAsync();
        Assert.Contains(detail.GetProperty("recipients").EnumerateArray(),
            r => r.GetProperty("email").GetString() == address && r.GetProperty("status").GetString() == "failed");

        // The address is now on the suppression list, so the next campaign skips it instead of mailing it again.
        var again = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Bounce again", subject = "The next one", audience = "custom",
            customRecipients = address, blocks = Blocks()
        }, _factory.OperatorToken);
        var secondId = (await again.BodyAsync()).GetProperty("id").GetGuid();
        await api.PostAsync($"/api/admin/campaigns/{secondId}/send", new { copyToMe = false }, _factory.OperatorToken);
        await WaitUntilSentAsync(api, secondId);

        var second = await (await api.GetAsync($"/api/admin/campaigns/{secondId}", _factory.OperatorToken)).BodyAsync();
        Assert.Contains(second.GetProperty("recipients").EnumerateArray(),
            r => r.GetProperty("email").GetString() == address && r.GetProperty("status").GetString() == "skipped");
    }

    private async Task WaitUntilSentAsync(Api api, Guid campaignId)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var detail = await (await api.GetAsync($"/api/admin/campaigns/{campaignId}", _factory.OperatorToken)).BodyAsync();
            if (detail.TryGetProperty("recipients", out var rows))
            {
                var statuses = rows.EnumerateArray().Select(r => r.GetProperty("status").GetString()).ToList();
                if (statuses.Count > 0 && statuses.All(s => s is "sent" or "failed" or "skipped")) return;
            }
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task A_callback_without_the_key_is_refused()
    {
        using var api = new Api(_factory);
        var wrong = await api.PostWithHeaderAsync("/api/public/email/events",
            new { type = "bounce", email = "nobody@example.com" }, "X-Email-Event-Key", "not-the-key");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }
}
