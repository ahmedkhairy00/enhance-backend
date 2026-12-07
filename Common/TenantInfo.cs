using Enhance.Api.Features.Admin;
using Enhance.Api.Infrastructure.Tenancy;

namespace Enhance.Api.Common;

public sealed class TenantInfo : ITenantInfo
{
    private readonly ITenantContext _context;
    public TenantInfo(ITenantContext context) => _context = context;
    public string Slug => _context.Slug ?? "unknown";
}
