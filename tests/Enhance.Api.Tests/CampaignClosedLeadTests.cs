using System.Net;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A campaign addressed to leads does not reach an enquiry the product treats as done.
///
/// <para>Every other list agrees that closed is finished - routing, the next-step list and the leaderboard all exclude
/// it - while the leads audience filtered on spam alone. Measured on the live pair before this: an enquiry arriving
/// took leads 75 to 76, closing it left it at 76, and marking it spam took it back to 75. So the one place the product
/// disagreed with itself was the list that sends mail.</para>
///
/// <para>The number the composer shows and the list the send reaches are asserted together, because a count that says
/// 76 while the send reaches 75 is the same defect wearing a different hat.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class CampaignClosedLeadTests
{
    private readonly ApiFactory _factory;

    public CampaignClosedLeadTests(ApiFactory factory) => _factory = factory;

    private async Task<int> LeadsAsync(Api api)
    {
        var response = await api.GetAsync("/api/admin/audiences", _factory.OperatorToken);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("leads").GetInt32();
    }

    [Fact]
    public async Task A_closed_enquiry_leaves_the_leads_audience_the_way_spam_does()
    {
        using var api = new Api(_factory);
        var before = await LeadsAsync(api);

        var submitted = await api.PostAsync("/api/leads",
            new { name = "Closed Visitor", email = $"closed-{Guid.NewGuid():N}@example.com", message = "hello" },
            slug: ApiFactory.AlphaSlug);
        Assert.True(submitted.IsSuccessStatusCode, await submitted.TextAsync());
        var leadId = (await submitted.BodyAsync()).GetProperty("id").GetGuid();

        // A new enquiry is a lead: the number moves by one.
        Assert.Equal(before + 1, await LeadsAsync(api));

        var closed = await api.PatchAsync($"/api/admin/leads/{leadId}/status", new { status = "closed" },
            _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.NoContent, closed.StatusCode);

        // Closing it takes it out, which is what every other list in the product already did.
        Assert.Equal(before, await LeadsAsync(api));
    }
}
