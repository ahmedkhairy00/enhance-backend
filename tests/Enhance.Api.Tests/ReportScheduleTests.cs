using System.Net;
using Enhance.Api.Features.Reports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The scheduled report: who it reaches, what it says, and that a workspace is mailed once per period and not once per
/// run. Every message in these tests goes to the file sender's outbox, which is a real message written to disk; no
/// SMTP is configured and nothing leaves the machine.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReportScheduleTests
{
    private readonly ApiFactory _factory;

    public ReportScheduleTests(ApiFactory factory) => _factory = factory;

    private ReportDeliveryJob Job() => new(
        _factory.Services.GetRequiredService<IServiceScopeFactory>(),
        _factory.Services.GetRequiredService<IConfiguration>(),
        NullLogger<ReportDeliveryJob>.Instance);

    private static int MessagesFor(string outbox, string address) =>
        Directory.Exists(outbox) ? Directory.GetFiles(outbox, $"*{address}*").Length : 0;

    [Fact]
    public async Task The_schedule_reads_back_with_the_egyptian_default_and_who_receives_it()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/reports/schedule", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var schedule = await response.BodyAsync();
        Assert.Equal(7, schedule.GetProperty("fiscalStartMonth").GetInt32());
        Assert.Equal(4, schedule.GetProperty("cadences").GetArrayLength());
        Assert.False(string.IsNullOrWhiteSpace(schedule.GetProperty("nextDue").GetString()));

        var recipients = schedule.GetProperty("recipients").EnumerateArray().ToList();
        Assert.Contains(recipients, row =>
            row.GetProperty("email").GetString() == ApiFactory.AdminEmail && row.GetProperty("receives").GetBoolean());
        // A salesperson is not a recipient: the report is for the people who run the workspace.
        Assert.DoesNotContain(recipients, row => row.GetProperty("role").GetString() == "Sales");
    }

    [Fact]
    public async Task The_fiscal_start_month_can_be_set_and_an_impossible_one_is_refused()
    {
        using var api = new Api(_factory);
        try
        {
            var refused = await api.PutAsync("/api/admin/reports/schedule", new { fiscalStartMonth = 13 }, _factory.OperatorToken);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

            var accepted = await api.PutAsync("/api/admin/reports/schedule", new { fiscalStartMonth = 1 }, _factory.OperatorToken);
            Assert.True(accepted.IsSuccessStatusCode, await accepted.TextAsync());

            var read = await api.GetAsync("/api/admin/reports/schedule", _factory.OperatorToken);
            Assert.Equal(1, (await read.BodyAsync()).GetProperty("fiscalStartMonth").GetInt32());
        }
        finally
        {
            await api.PutAsync("/api/admin/reports/schedule", new { fiscalStartMonth = 7 }, _factory.OperatorToken);
        }
    }

    [Fact]
    public async Task The_preview_renders_the_report_email_a_manager_would_open()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/admin/reports/schedule/preview", _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var preview = await response.BodyAsync();
        var html = preview.GetProperty("html").GetString()!;
        Assert.Contains("Enquiries received", html);
        Assert.Contains("Available pipeline", html);
        Assert.Contains("permissions screen", html);
        Assert.False(string.IsNullOrWhiteSpace(preview.GetProperty("periodLabel").GetString()));
    }

    [Fact]
    public async Task A_closed_period_is_emailed_once_and_a_second_run_sends_nothing()
    {
        var outbox = _factory.OutboxPath;
        var before = MessagesFor(outbox, ApiFactory.AdminEmail);

        var job = Job();
        var first = await job.RunAsync(new DateOnly(2026, 12, 16), CancellationToken.None);
        var alpha = first.Tenants.Single(tenant => tenant.Slug == ApiFactory.AlphaSlug);
        Assert.Equal("Fortnight", alpha.Cadence);
        // The 16th closes the 1st to the 15th; this used to assert the 16th, which was the day counted twice.
        Assert.Equal("2026-12-15", alpha.PeriodEnd);
        Assert.True(alpha.Sent, $"cadence={alpha.Cadence} end={alpha.PeriodEnd} recipients={alpha.Recipients} note={alpha.Note}");
        Assert.True(MessagesFor(outbox, ApiFactory.AdminEmail) > before);

        var second = await job.RunAsync(new DateOnly(2026, 12, 16), CancellationToken.None);
        var again = second.Tenants.Single(tenant => tenant.Slug == ApiFactory.AlphaSlug);
        Assert.False(again.Sent);
        Assert.Equal("already sent", again.Note);
    }

    [Fact]
    public async Task A_day_that_closes_no_period_sends_nothing()
    {
        var outcome = await Job().RunAsync(new DateOnly(2026, 12, 20), CancellationToken.None);
        Assert.All(outcome.Tenants, tenant => Assert.Null(tenant.Cadence));
    }

    [Fact]
    public async Task Switching_the_report_off_for_a_role_stops_it_for_that_role_only()
    {
        using var api = new Api(_factory);
        var outbox = _factory.OutboxPath;
        var adminBefore = MessagesFor(outbox, ApiFactory.AdminEmail);
        var managerBefore = MessagesFor(outbox, "manager@alpha.local");

        var off = await api.PutAsync("/api/admin/permissions/role/Manager/admin.reports.scheduled",
            new { isVisible = false }, _factory.OperatorToken);
        Assert.True(off.IsSuccessStatusCode, await off.TextAsync());
        try
        {
            var outcome = await Job().RunAsync(new DateOnly(2027, 1, 1), CancellationToken.None);
            var alpha = outcome.Tenants.Single(tenant => tenant.Slug == ApiFactory.AlphaSlug);
            Assert.True(alpha.Sent, alpha.Note);
            Assert.True(MessagesFor(outbox, ApiFactory.AdminEmail) > adminBefore);
            Assert.Equal(managerBefore, MessagesFor(outbox, "manager@alpha.local"));
        }
        finally
        {
            await api.DeleteAsync("/api/admin/permissions/role/Manager/admin.reports.scheduled", _factory.OperatorToken);
        }
    }
}
