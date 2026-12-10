using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Reports;

/// <summary>What happened to one workspace on one run.</summary>
public sealed record TenantReportOutcome(string Slug, string? Cadence, string? PeriodEnd, int Recipients, bool Sent, string? Note);

public sealed record ReportRunOutcome(DateOnly Today, IReadOnlyList<TenantReportOutcome> Tenants);

/// <summary>
/// The scheduled report: once a day it asks every workspace whether a period closed today, and if one did, it emails
/// the numbers to the people that workspace allows.
///
/// Why a daily job instead of a cron per period: a period boundary is a date, not a fixed clock expression, and a
/// workspace chooses its own fiscal start month. Asking "did a period close today" once a day answers every cadence
/// in one place, and the record of what was already sent makes a second run on the same day send nothing.
///
/// Hangfire runs this inside the web application, so on a host that sleeps the report goes out when the site wakes
/// rather than at the minute it was due.
/// </summary>
public sealed class ReportDeliveryJob
{
    public const string FiscalMonthKey = "reports.fiscalStartMonth";
    public const string LastSentPrefix = "reports.last.";
    public const string LastSentAtKey = "reports.lastSentAt";
    public const string TimeZoneKey = "Reports:TimeZone";
    public const string DefaultTimeZone = "Africa/Cairo";

    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _config;
    private readonly ILogger<ReportDeliveryJob> _log;

    public ReportDeliveryJob(IServiceScopeFactory scopes, IConfiguration config, ILogger<ReportDeliveryJob> log)
    {
        _scopes = scopes;
        _config = config;
        _log = log;
    }

    /// <summary>The workspace's own calendar day. A report due on the 1st is due on the 1st in Cairo.</summary>
    public static DateOnly Today(IConfiguration config)
    {
        var name = config[TimeZoneKey];
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(name) ? DefaultTimeZone : name);
        }
        catch (TimeZoneNotFoundException)
        {
            zone = TimeZoneInfo.Utc;
        }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    /// <summary>The Hangfire entry point. Hangfire stores a method that returns a plain Task, so the outcome of a
    /// scheduled run is logged here and returned to callers that ask for it directly.</summary>
    public async Task RunScheduled()
    {
        var outcome = await RunAsync(Today(_config), CancellationToken.None);
        foreach (var tenant in outcome.Tenants.Where(t => t.Cadence is not null))
            _log.LogInformation("Report {Cadence} for {Slug} ending {End}: {Recipients} sent, {Note}",
                tenant.Cadence, tenant.Slug, tenant.PeriodEnd, tenant.Recipients, tenant.Note ?? "ok");
    }

    public async Task<ReportRunOutcome> RunAsync(DateOnly today, CancellationToken ct)
    {
        var outcomes = new List<TenantReportOutcome>();

        List<Tenant> tenants;
        using (var scope = _scopes.CreateScope())
        {
            // No tenant set: the workspace list itself lives on the platform connection.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            tenants = await db.Tenants.AsNoTracking().Where(t => t.IsActive && t.DeletedAt == null).ToListAsync(ct);
        }

        foreach (var tenant in tenants)
        {
            ct.ThrowIfCancellationRequested();
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(tenant);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var settings = await db.SiteSettings.AsNoTracking()
                .Where(s => s.Key == FiscalMonthKey || s.Key.StartsWith(LastSentPrefix))
                .ToListAsync(ct);

            var startMonth = FiscalCalendar.StartMonth(
                int.TryParse(settings.FirstOrDefault(s => s.Key == FiscalMonthKey)?.Value, out var stored) ? stored : null);

            var due = FiscalCalendar.Due(today, startMonth);
            if (due is null)
            {
                outcomes.Add(new(tenant.Slug, null, null, 0, false, "no period closes today"));
                continue;
            }

            var lastKey = LastSentPrefix + due.Cadence;
            var periodEnd = due.End.ToString("yyyy-MM-dd");
            if (settings.FirstOrDefault(s => s.Key == lastKey)?.Value == periodEnd)
            {
                outcomes.Add(new(tenant.Slug, due.Cadence.ToString(), periodEnd, 0, false, "already sent"));
                continue;
            }

            var recipients = await RecipientsAsync(db, ct);
            if (recipients.Count == 0)
            {
                outcomes.Add(new(tenant.Slug, due.Cadence.ToString(), periodEnd, 0, false,
                    "nobody in this workspace holds the report switch"));
                continue;
            }

            var brand = await db.SiteSettings.AsNoTracking().Where(s => s.Key == "brand.name")
                .Select(s => s.Value).FirstOrDefaultAsync(ct) ?? tenant.Name;

            var report = await PeriodReportBuilder.BuildAsync(db, tenant.Name, due, startMonth, ct);
            var mail = ReportMail.Render(report, brand);
            var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
            var subject = report.Subject(brand);

            var sent = 0;
            string? failure = null;
            foreach (var (email, name) in recipients)
            {
                try
                {
                    await sender.SendAsync(new EmailMessage(email, name, subject, mail.Html, mail.Text), ct);
                    sent++;
                }
                catch (Exception ex)
                {
                    failure = ex.Message;
                    _log.LogWarning(ex, "Report for {Slug} could not be sent to {Email}", tenant.Slug, email);
                }
            }

            // The mark is written even when every send failed: the next run is tomorrow, and the record of an attempt
            // is more useful than a workspace being mailed the same report repeatedly through the night.
            await MarkSentAsync(db, lastKey, periodEnd, today, ct);
            outcomes.Add(new(tenant.Slug, due.Cadence.ToString(), periodEnd, sent, sent > 0, failure));
        }

        return new ReportRunOutcome(today, outcomes);
    }

    /// <summary>
    /// Who receives the report: a person with the Admin or Manager role who still holds the report switch. The switch
    /// is the one on the permissions screen, so an admin turning it off for a role or for one person stops the email
    /// for exactly them.
    /// </summary>
    private static async Task<List<(string Email, string? Name)>> RecipientsAsync(AppDbContext db, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive && u.Email != null)
            .Select(u => new { u.Id, u.FullName, u.Email }).ToListAsync(ct);
        var userRoles = await db.UserRoles.AsNoTracking().ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name ?? string.Empty, ct);

        var result = new List<(string, string?)>();
        foreach (var user in users)
        {
            var names = userRoles.Where(ur => ur.UserId == user.Id)
                .Select(ur => roles.TryGetValue(ur.RoleId, out var name) ? name : string.Empty)
                .Where(name => name.Length > 0)
                .ToList();
            if (!names.Any(name => name is "Admin" or "Manager")) continue;
            if (!await ComponentResolver.HoldsAsync(db, user.Id, names, ComponentRegistry.AdminReportsScheduled, ct)) continue;
            result.Add((user.Email!, user.FullName));
        }
        return result;
    }

    private static async Task MarkSentAsync(AppDbContext db, string key, string periodEnd, DateOnly today, CancellationToken ct)
    {
        var setting = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            db.SiteSettings.Add(new SiteSetting { Key = key, Value = periodEnd, Group = "reports" });
        }
        else
        {
            setting.Value = periodEnd;
        }

        var stamp = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == LastSentAtKey, ct);
        if (stamp is null) db.SiteSettings.Add(new SiteSetting { Key = LastSentAtKey, Value = today.ToString("yyyy-MM-dd"), Group = "reports" });
        else stamp.Value = today.ToString("yyyy-MM-dd");

        await db.SaveChangesAsync(ct);
    }
}
