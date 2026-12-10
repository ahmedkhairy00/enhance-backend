using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Configuration;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Tenancy;

public sealed class TenantStore
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _config;

    public TenantStore(IServiceScopeFactory scopes, IConfiguration config)
    {
        _scopes = scopes;
        _config = config;
    }

    public async Task<Tenant?> FindAsync(string? slugOrDomain, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slugOrDomain)) return null;
        var value = slugOrDomain.Trim().ToLowerInvariant();
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Tenants.AsNoTracking()
            .FirstOrDefaultAsync(t => t.IsActive && t.DeletedAt == null && (t.Slug == value || t.PrimaryDomain == value), ct);
    }

    public async Task<Tenant?> GetDefaultAsync(CancellationToken ct = default)
    {
        var slug = Settings.Read(_config, "Tenancy:DefaultSlug") ?? "enhance";
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.IsActive && t.DeletedAt == null && t.Slug == slug, ct)
               ?? await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.IsActive && t.DeletedAt == null, ct);
    }
}
