using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Infrastructure.Subscriptions;

public enum PlanLimit { Properties, Projects, Users, StorageMb, Languages }

public sealed record LimitState(string Key, string Label, int Limit, int Used, bool IsReached);
public sealed record PlanFeatureDto(string Label, bool IsIncluded);

/// <summary>A plan refusal with the numbers behind it, so a screen can say it in the reader's language.</summary>
public sealed record PlanDenial(string Code, string Message, IReadOnlyDictionary<string, object?> Parameters);
public sealed record EntitlementSnapshot(
    string PlanCode, string PlanName, string Status, string Currency, decimal Amount,
    DateTimeOffset? TrialEndsAt, DateTimeOffset? RenewsAt, bool IsReadOnly,
    bool AllowsCampaigns, bool AllowsCustomDomain,
    IReadOnlyList<LimitState> Limits, IReadOnlyList<PlanFeatureDto> Features);

/// <summary>
/// The single place where plan limits are enforced. Every write endpoint asks here instead of
/// counting rows itself, so a new limit is added once and applies everywhere.
/// </summary>
public sealed class EntitlementService
{
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;

    public EntitlementService(AppDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public async Task<Subscription?> CurrentAsync(CancellationToken ct = default) =>
        await _db.Subscriptions.AsNoTracking()
            .Include(s => s.Plan).ThenInclude(p => p!.Features)
            .Where(s => s.Status != SubscriptionStatus.Canceled)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<EntitlementSnapshot> SnapshotAsync(CancellationToken ct = default)
    {
        var subscription = await CurrentAsync(ct);
        var plan = subscription?.Plan;

        var properties = await _db.Properties.CountAsync(ct);
        var projects = await _db.Projects.CountAsync(ct);
        var users = await _db.Users.CountAsync(ct);
        var storageBytes = await _db.MediaAssets.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0;
        var languages = await _db.Languages.CountAsync(l => l.IsActive, ct);

        var limits = new List<LimitState>
        {
            new("properties", "Properties", plan?.MaxProperties ?? 0, properties, plan is not null && plan.MaxProperties <= properties),
            new("projects", "Projects", plan?.MaxProjects ?? 0, projects, plan is not null && plan.MaxProjects <= projects),
            new("users", "Users", plan?.MaxUsers ?? 0, users, plan is not null && plan.MaxUsers <= users),
            new("storageMb", "Storage (MB)", plan?.MaxStorageMb ?? 0, (int)(storageBytes / (1024 * 1024)), plan is not null && plan.MaxStorageMb <= storageBytes / (1024 * 1024)),
            new("languages", "Languages", plan?.MaxLanguages ?? 0, languages, plan is not null && plan.MaxLanguages <= languages)
        };

        var expired = subscription is not null &&
                      ((subscription.Status == SubscriptionStatus.Trialing && subscription.TrialEndsAt < DateTimeOffset.UtcNow) ||
                       (subscription.Status == SubscriptionStatus.PastDue && subscription.CurrentPeriodEnd < DateTimeOffset.UtcNow) ||
                       subscription.Status == SubscriptionStatus.Canceled);

        return new EntitlementSnapshot(
            plan?.Code ?? "none",
            plan?.Name ?? "No plan",
            expired ? "Expired" : (subscription?.Status.ToString() ?? "None"),
            subscription?.Currency ?? "EGP",
            subscription?.Amount ?? 0,
            subscription?.TrialEndsAt,
            subscription?.CurrentPeriodEnd,
            expired,
            !expired && (plan?.AllowsCampaigns ?? false),
            !expired && (plan?.AllowsCustomDomain ?? false),
            limits,
            plan?.Features.OrderBy(f => f.SortOrder).Select(f => new PlanFeatureDto(f.Label, f.IsIncluded)).ToList() ?? new List<PlanFeatureDto>());
    }

    /// <summary>Returns null when the write is allowed, otherwise the message to show.</summary>
    public async Task<string?> DenyReasonAsync(PlanLimit limit, int adding = 1, CancellationToken ct = default) =>
        (await DenialAsync(limit, adding, ct))?.Message;

    /// <summary>
    /// The same refusal as <see cref="DenyReasonAsync"/>, with a stable code and the numbers the sentence carries, so a
    /// screen can say it in its own language. The English sentence stays for the log and for a client that does not
    /// translate.
    /// </summary>
    public async Task<PlanDenial?> DenialAsync(PlanLimit limit, int adding = 1, CancellationToken ct = default)
    {
        var snapshot = await SnapshotAsync(ct);
        if (snapshot.IsReadOnly)
            return new PlanDenial("plan.read_only",
                "This workspace is read only because the subscription is not active. Pick a plan to keep editing.",
                new Dictionary<string, object?>
                {
                    ["plan"] = snapshot.PlanName, ["planCode"] = snapshot.PlanCode
                });

        var key = limit switch
        {
            PlanLimit.Properties => "properties",
            PlanLimit.Projects => "projects",
            PlanLimit.Users => "users",
            PlanLimit.StorageMb => "storageMb",
            _ => "languages"
        };

        var state = snapshot.Limits.FirstOrDefault(l => l.Key == key);
        if (state is null) return null;
        if (state.Limit <= 0) return null;
        if (state.Used + adding <= state.Limit) return null;

        return new PlanDenial("plan.limit_reached",
            $"{state.Label} limit reached: the {snapshot.PlanName} plan allows {state.Limit}, you have {state.Used}. Upgrade the plan to add more.",
            new Dictionary<string, object?>
            {
                ["resource"] = key, ["label"] = state.Label,
                ["plan"] = snapshot.PlanName, ["planCode"] = snapshot.PlanCode,
                ["limit"] = state.Limit, ["used"] = state.Used
            });
    }
}
