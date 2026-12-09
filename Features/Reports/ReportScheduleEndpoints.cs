using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Infrastructure.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Reports;

public sealed record ReportCadenceDto(string Cadence, string Label, string? LastSentPeriod, string? NextDue);

public sealed record ReportRecipientDto(Guid Id, string Name, string? Email, string Role, bool Receives);

public sealed record ReportScheduleDto(int FiscalStartMonth, string TimeZone, string? NextDue, string? LastSentAt,
    IReadOnlyList<ReportCadenceDto> Cadences, IReadOnlyList<ReportRecipientDto> Recipients);

public sealed record ReportFiscalRequest(int FiscalStartMonth);

public sealed record ReportPreviewDto(string Subject, string PeriodLabel, string Range, string Html);

/// <summary>
/// The report schedule as the workspace sees it: which month its fiscal year starts in, when the next report is due,
/// what each cadence last sent, and who the report actually reaches. The last part is the permissions screen's answer
/// read back, so an admin can see the effect of a switch without waiting for the next report to arrive or not arrive.
/// </summary>
public static class ReportScheduleEndpoints
{
    public static IEndpointRouteBuilder MapReportScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var schedule = app.MapGroup("/admin/reports/schedule").WithTags("Admin: Report schedule")
            .RequireAuthorization("Admin")
            .AddEndpointFilter(ComponentGuard.Require("admin.reports"));

        schedule.MapGet("/", async (AppDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var today = ReportDeliveryJob.Today(config);
            var settings = await db.SiteSettings.AsNoTracking()
                .Where(s => s.Key == ReportDeliveryJob.FiscalMonthKey || s.Key.StartsWith(ReportDeliveryJob.LastSentPrefix)
                            || s.Key == ReportDeliveryJob.LastSentAtKey)
                .ToListAsync(ct);

            var startMonth = FiscalCalendar.StartMonth(
                int.TryParse(settings.FirstOrDefault(s => s.Key == ReportDeliveryJob.FiscalMonthKey)?.Value, out var stored)
                    ? stored
                    : null);

            var cadences = Enum.GetValues<ReportCadence>().Select(cadence =>
            {
                var last = settings.FirstOrDefault(s => s.Key == ReportDeliveryJob.LastSentPrefix + cadence)?.Value;
                var next = NextFor(cadence, today, startMonth);
                var label = Label(cadence, startMonth);
                return new ReportCadenceDto(cadence.ToString(), label, last, next?.ToString("yyyy-MM-dd"));
            }).ToList();

            return Results.Ok(new ReportScheduleDto(
                startMonth,
                config[ReportDeliveryJob.TimeZoneKey] ?? ReportDeliveryJob.DefaultTimeZone,
                FiscalCalendar.NextDue(today, startMonth)?.ToString("yyyy-MM-dd"),
                settings.FirstOrDefault(s => s.Key == ReportDeliveryJob.LastSentAtKey)?.Value,
                cadences,
                await RecipientsAsync(db, ct)));
        })
        .WithName("GetReportSchedule");

        // The fiscal start month is the workspace's own: an Egyptian company starts in July, a Gulf company often in
        // January, and "mid-year" is a different date in each.
        schedule.MapPut("/", async (ReportFiscalRequest request, AppDbContext db, CancellationToken ct) =>
        {
            if (request.FiscalStartMonth is < 1 or > 12)
                return new FieldErrors().Range("fiscalStartMonth", request.FiscalStartMonth, 1, 12).Problem();

            var setting = await db.SiteSettings.FirstOrDefaultAsync(s => s.Key == ReportDeliveryJob.FiscalMonthKey, ct);
            if (setting is null)
                db.SiteSettings.Add(new SiteSetting
                {
                    Key = ReportDeliveryJob.FiscalMonthKey,
                    Value = request.FiscalStartMonth.ToString(),
                    Group = "reports"
                });
            else
                setting.Value = request.FiscalStartMonth.ToString();

            await db.SaveChangesAsync(ct);
            return Results.Ok(new { fiscalStartMonth = request.FiscalStartMonth });
        })
        .WithName("UpdateReportSchedule");

        // What the last report looked like, rendered by the same mailer the job uses, so an admin can check the email
        // itself rather than take the schedule on trust.
        schedule.MapGet("/preview", async (AppDbContext db, IConfiguration config, IOptions<EmailOptions> options,
            CancellationToken ct) =>
        {
            var today = ReportDeliveryJob.Today(config);
            var stored = await db.SiteSettings.AsNoTracking()
                .Where(s => s.Key == ReportDeliveryJob.FiscalMonthKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
            var startMonth = FiscalCalendar.StartMonth(int.TryParse(stored, out var month) ? month : null);

            var day = FiscalCalendar.LastDue(today, startMonth) ?? today;
            var period = FiscalCalendar.Due(day, startMonth);
            if (period is null) return ApiResults.NotFound("No report period has closed yet.");

            var brand = await db.SiteSettings.AsNoTracking().Where(s => s.Key == "brand.name")
                .Select(s => s.Value).FirstOrDefaultAsync(ct) ?? "Enhance";
            var workspace = await db.Tenants.AsNoTracking().Where(t => t.Id == db.CurrentTenantId)
                .Select(t => t.Name).FirstOrDefaultAsync(ct) ?? brand;

            var report = await PeriodReportBuilder.BuildAsync(db, workspace, period, startMonth, ct);
            var mail = ReportMail.Render(report, brand);
            return Results.Ok(new ReportPreviewDto(report.Subject(brand), report.PeriodLabel, report.Range, mail.Html));
        })
        .WithName("PreviewReportSchedule");

        return app;
    }

    private static DateOnly? NextFor(ReportCadence cadence, DateOnly today, int startMonth)
    {
        for (var offset = 1; offset <= 400; offset++)
        {
            var candidate = today.AddDays(offset);
            if (FiscalCalendar.Due(candidate, startMonth)?.Cadence == cadence) return candidate;
        }
        return null;
    }

    private static string Label(ReportCadence cadence, int startMonth) => cadence switch
    {
        ReportCadence.Fortnight => "Every 15 days: the 1st and the 16th",
        ReportCadence.Quarter => "Every quarter, at the end of each third fiscal month",
        ReportCadence.MidYear => "At the end of the sixth fiscal month",
        _ => "At the end of the fiscal year"
    };

    private static async Task<List<ReportRecipientDto>> RecipientsAsync(AppDbContext db, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive)
            .Select(u => new { u.Id, u.FullName, u.Email }).ToListAsync(ct);
        var userRoles = await db.UserRoles.AsNoTracking().ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name ?? string.Empty, ct);

        var rows = new List<ReportRecipientDto>();
        foreach (var user in users)
        {
            var names = userRoles.Where(ur => ur.UserId == user.Id)
                .Select(ur => roles.TryGetValue(ur.RoleId, out var name) ? name : string.Empty)
                .Where(name => name.Length > 0)
                .ToList();
            var staff = names.FirstOrDefault(name => name is "Admin" or "Manager");
            if (staff is null) continue;

            var receives = await ComponentResolver.HoldsAsync(db, user.Id, names, ComponentRegistry.AdminReportsScheduled, ct);
            rows.Add(new ReportRecipientDto(user.Id, user.FullName, user.Email, staff, receives));
        }
        return rows;
    }
}
