namespace Enhance.Api.Infrastructure.Tenancy;

/// <summary>
/// Who the request is, when it is an owner rather than a member of a company.
///
/// An owner is not a workspace user: he works with several companies, so he cannot belong to one of them. He signs in
/// on his own routes, his token carries <see cref="Claim"/> instead of the tenant claim, and this context is what the
/// owner tables filter on. It is a separate interface from <see cref="ITenantContext"/> on purpose: a request is one
/// or the other, never both, and the model has no row that both sides may write.
///
/// It starts empty on every request. Nothing fills it from a header, a query string or a host name, the way the tenant
/// is resolved for an anonymous visitor: an owner's rows are his own, and the only thing that may say who he is is a
/// token that was signed for him.
/// </summary>
public interface IOwnerContext
{
    Guid OwnerAccountId { get; }
    bool IsResolved { get; }

    void Set(Guid ownerAccountId);
}

public sealed class OwnerContext : IOwnerContext
{
    public Guid OwnerAccountId { get; private set; }
    public bool IsResolved { get; private set; }

    public void Set(Guid ownerAccountId)
    {
        OwnerAccountId = ownerAccountId;
        IsResolved = true;
    }
}

/// <summary>The claim an owner's token carries. A token never carries both this and the tenant claim.</summary>
public static class OwnerClaims
{
    public const string OwnerClaim = "owner";

    /// <summary>Who the owner is, for the audit trail on a decision he took.</summary>
    public const string NameClaim = "owner_name";
}
