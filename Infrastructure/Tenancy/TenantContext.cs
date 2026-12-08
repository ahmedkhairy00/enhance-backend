using Enhance.Api.Domain;

namespace Enhance.Api.Infrastructure.Tenancy;

public interface ITenantContext
{
    Guid TenantId { get; }
    string? Slug { get; }
    string? ConnectionString { get; }
    bool IsResolved { get; }
    void Set(Tenant tenant);
}

public sealed class TenantContext : ITenantContext
{
    public Guid TenantId { get; private set; }
    public string? Slug { get; private set; }
    public string? ConnectionString { get; private set; }
    public bool IsResolved { get; private set; }

    public void Set(Tenant tenant)
    {
        TenantId = tenant.Id;
        Slug = tenant.Slug;
        ConnectionString = string.IsNullOrWhiteSpace(tenant.ConnectionString) ? null : tenant.ConnectionString;
        IsResolved = true;
    }
}
