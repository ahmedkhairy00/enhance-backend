using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Leads;

public sealed record LeadRequest(string Name, string Email, string? Phone, string? Message, Guid? PropertyId, string? Source, string? Company);

public sealed record LeadDto(Guid Id, string Name, string Email, string? Phone, string? Message, string Status,
    string? Source, Guid? PropertyId, string? PropertyTitle, DateTimeOffset CreatedAt);

public sealed record LeadStatusRequest(string Status);

public static class LeadEndpoints
{
    public static IEndpointRouteBuilder MapLeadEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/leads", async (LeadRequest request, AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name)) return ApiResults.BadRequest("Name is required.");
            if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@')) return ApiResults.BadRequest("A valid email is required.");
            if (request.Message is { Length: > 4000 }) return ApiResults.BadRequest("Message is too long.");
            if (!string.IsNullOrWhiteSpace(request.Company)) return Results.Ok(new { id = Guid.Empty, status = "ignored" });

            if (request.PropertyId is not null && !await db.Properties.AnyAsync(p => p.Id == request.PropertyId, ct))
                return ApiResults.NotFound("Property not found.");

            var lead = new Lead
            {
                Name = request.Name.Trim(),
                Email = request.Email.Trim().ToLowerInvariant(),
                Phone = request.Phone?.Trim(),
                Message = request.Message?.Trim(),
                Source = string.IsNullOrWhiteSpace(request.Source) ? "website" : request.Source.Trim(),
                PropertyId = request.PropertyId
            };
            db.Leads.Add(lead);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/admin/leads/{lead.Id}", new { lead.Id, status = lead.Status.ToString().ToLowerInvariant() });
        })
        .WithTags("Leads")
        .WithName("CreateLead")
        .AllowAnonymous();

        var admin = app.MapGroup("/admin/leads").WithTags("Admin: Leads").RequireAuthorization("Staff");

        admin.MapGet("/", async (AppDbContext db, CancellationToken ct, string? status = null, int page = 1, int pageSize = 25) =>
        {
            var query = db.Leads.AsNoTracking().Include(l => l.Property).AsQueryable();
            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<LeadStatus>(status, true, out var parsed))
                query = query.Where(l => l.Status == parsed);

            var (currentPage, size, skip) = Paging.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(l => l.CreatedAt).Skip(skip).Take(size).ToListAsync(ct);
            var mapped = items.Select(l => new LeadDto(l.Id, l.Name, l.Email, l.Phone, l.Message,
                l.Status.ToString().ToLowerInvariant(), l.Source, l.PropertyId, l.Property?.Title, l.CreatedAt)).ToList();
            return Results.Ok(new PagedResult<LeadDto>(mapped, currentPage, size, total));
        });

        admin.MapPatch("/{id:guid}/status", async (Guid id, LeadStatusRequest request, AppDbContext db, CancellationToken ct) =>
        {
            var lead = await db.Leads.FirstOrDefaultAsync(l => l.Id == id, ct);
            if (lead is null) return ApiResults.NotFound("Lead not found.");
            if (!Enum.TryParse<LeadStatus>(request.Status, true, out var parsed))
                return ApiResults.BadRequest($"Unknown status '{request.Status}'.");
            lead.Status = parsed;
            if (parsed == LeadStatus.Contacted && lead.ContactedAt is null) lead.ContactedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }
}
