using System.Net;
using System.Text.Json;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A body the framework cannot bind must still name the field it could not read.
///
/// Measured on the deployed pair before this: saving a new contract with nothing filled answered 400 with
/// {"type":…,"title":"Bad Request","status":400,"traceId":…} - no errors, no detail, nothing a screen could point at.
/// The contract editor sends propertyId:"" and issueDate:"", and the request record declares both as a Guid and a
/// DateOnly, so binding rejected the body before the endpoint's own Validate() - which does produce per-field errors -
/// ever ran. The same shape exists wherever a request record declares a value type without a question mark.
///
/// These tests assert the two things the fix promised: the field is named, and it is named the way the caller sent it
/// (the JSON path), not the way the C# record spells it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BindingFailureTests
{
    private readonly ApiFactory _factory;

    public BindingFailureTests(ApiFactory factory) => _factory = factory;

    private async Task<JsonElement> RefusedAsync(string path, object payload)
    {
        using var api = new Api(_factory);
        var response = await api.PostAsync(path, payload, _factory.OperatorToken);
        var body = await response.BodyAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
            $"POST {path} answered {(int)response.StatusCode} instead of 400: {body}");
        Assert.True(body.TryGetProperty("errors", out _), $"POST {path} answered a 400 with no errors object: {body}");
        return body;
    }

    /// <summary>
    /// The exact body the contract editor sends when nothing is filled in. Both members are value types on the record,
    /// so both fail during binding rather than in validation - which is the case that used to answer a bare 400.
    /// </summary>
    [Fact]
    public async Task A_contract_body_that_cannot_bind_names_the_guid_and_the_date()
    {
        var body = await RefusedAsync("/api/admin/contracts", new { propertyId = "", issueDate = "" });
        var errors = body.GetProperty("errors");

        Assert.True(errors.TryGetProperty("propertyId", out var propertyId), $"no propertyId in {errors}");
        Assert.True(errors.TryGetProperty("issueDate", out var issueDate), $"no issueDate in {errors}");
        Assert.NotEmpty(propertyId.EnumerateArray());
        Assert.NotEmpty(issueDate.EnumerateArray());
    }

    /// <summary>
    /// The same record, reached with a value of the wrong kind rather than an empty string, so the fix is not a
    /// special case for "".
    /// </summary>
    [Fact]
    public async Task A_contract_body_with_a_value_of_the_wrong_kind_names_the_same_field()
    {
        var body = await RefusedAsync("/api/admin/contracts", new { propertyId = "not-a-guid" });

        Assert.True(body.GetProperty("errors").TryGetProperty("propertyId", out _), $"no propertyId in {body}");
    }

    /// <summary>
    /// The other record whose dates are not nullable: asking a unit's owner for an appointment with the two date
    /// fields empty. It answers the same way, which is what makes this a class fix rather than a contract fix.
    /// </summary>
    [Fact]
    public async Task An_appointment_ask_that_cannot_bind_names_both_dates()
    {
        var resources = await _factory.ResourcesAsync();
        var body = await RefusedAsync($"/api/units/{resources.AlphaPropertyId}/appointments", new { start = "", end = "" });
        var errors = body.GetProperty("errors");

        Assert.True(errors.TryGetProperty("start", out _), $"no start in {errors}");
        Assert.True(errors.TryGetProperty("end", out _), $"no end in {errors}");
    }

    /// <summary>
    /// The third record: booking from the back office, where the unit is a Guid and the time a DateTimeOffset. The
    /// same empty string the editor sends for the contract arrives here as an empty unit, and the answer names it.
    ///
    /// A body that is not JSON at all is refused by the framework before any endpoint runs, and this fix cannot reach
    /// it - it is stated in the PR rather than papered over with a test that would enshrine a bare 400.
    /// </summary>
    [Fact]
    public async Task A_booking_that_cannot_bind_names_the_unit()
    {
        var body = await RefusedAsync("/api/admin/appointments", new
        {
            propertyId = "",
            name = "Binding Test",
            email = "binding@test.local",
            startsAt = "2027-01-05T10:00:00Z"
        });

        Assert.True(body.GetProperty("errors").TryGetProperty("propertyId", out var propertyId), $"no propertyId in {body}");
        Assert.NotEmpty(propertyId.EnumerateArray());
    }
}
