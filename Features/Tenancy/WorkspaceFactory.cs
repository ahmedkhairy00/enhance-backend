using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Tenancy;

/// <summary>One workspace to create, as it arrives from a list, a CSV row or the admin screen.</summary>
public sealed record WorkspaceRow(string? CompanyName, string? FullName, string? Email, string? Password, string? PlanCode);

/// <summary>What happened to one row: created, skipped (already there) or failed, with the reason.</summary>
public sealed record WorkspaceOutcome(
    string CompanyName,
    string Email,
    string Status,
    string? Slug,
    string? Reason,
    string? OwnerEmail = null);

public sealed record WorkspaceBulkResult(int Created, int Skipped, int Failed, bool DryRun, IReadOnlyList<WorkspaceOutcome> Results);

/// <summary>
/// Creates workspaces the way signup does: a slug from the company name that is unique across the platform, the
/// trial subscription the plan defines, and one owner account with the Admin role. The slug rule is the same
/// Slugger.Create plus Slugger.UniqueAsync pair signup uses, so a company created in bulk resolves at the same
/// address it would have got one at a time.
///
/// Nothing here throws for a bad row. A list of two hundred companies should not stop on row nine, so each row
/// comes back with its own outcome and the caller reads the whole report.
/// </summary>
public sealed class WorkspaceFactory
{
    /// <summary>One request is a batch, not a migration: past this the caller should split the file.</summary>
    public const int MaxPerRequest = 500;

    private readonly AppDbContext _db;
    private readonly UserManager<AppUser> _users;
    private readonly RoleManager<IdentityRole<Guid>> _roles;
    private readonly IConfiguration _config;

    public WorkspaceFactory(AppDbContext db, UserManager<AppUser> users, RoleManager<IdentityRole<Guid>> roles, IConfiguration config)
    {
        _db = db;
        _users = users;
        _roles = roles;
        _config = config;
    }

    public async Task<WorkspaceBulkResult> CreateAsync(IEnumerable<WorkspaceRow> rows, string? defaultPassword, bool dryRun, CancellationToken ct)
    {
        var results = new List<WorkspaceOutcome>();
        var created = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var row in rows.Take(MaxPerRequest))
        {
            var outcome = await CreateOneAsync(row, defaultPassword, dryRun, ct);
            switch (outcome.Status)
            {
                case "created":
                case "would-create":
                    created++;
                    break;
                case "skipped":
                    skipped++;
                    break;
                default:
                    failed++;
                    break;
            }
            results.Add(outcome);
        }

        return new WorkspaceBulkResult(created, skipped, failed, dryRun, results);
    }

    private async Task<WorkspaceOutcome> CreateOneAsync(WorkspaceRow row, string? defaultPassword, bool dryRun, CancellationToken ct)
    {
        var company = (row.CompanyName ?? string.Empty).Trim();
        var fullName = (row.FullName ?? string.Empty).Trim();
        var email = (row.Email ?? string.Empty).Trim().ToLowerInvariant();
        var password = (row.Password ?? string.Empty).Trim() is { Length: > 0 } given ? given : (defaultPassword ?? string.Empty).Trim();

        if (company.Length < RuleSet.NameMin || company.Length > RuleSet.NameMax)
            return Fail(company, email, $"the company name must be {RuleSet.NameMin} to {RuleSet.NameMax} characters");
        if (fullName.Length < RuleSet.NameMin || fullName.Length > RuleSet.NameMax)
            return Fail(company, email, $"the owner name must be {RuleSet.NameMin} to {RuleSet.NameMax} characters");
        if (!LooksLikeEmail(email))
            return Fail(company, email, "that is not an email address");
        if (password.Length < RuleSet.PasswordMin)
            return Fail(company, email, $"the password must be at least {RuleSet.PasswordMin} characters, or set one default password for the whole file");

        if (await _db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email, ct))
            return new WorkspaceOutcome(company, email, "skipped", null, "that email already has an account");

        var terms = TrialTerms.From(_config);
        var planCode = string.IsNullOrWhiteSpace(row.PlanCode) ? terms.PlanCode : row.PlanCode!.Trim();
        var plan = await _db.Plans.FirstOrDefaultAsync(p => p.Code == planCode && p.IsActive, ct)
                   ?? await _db.Plans.OrderBy(p => p.SortOrder).FirstOrDefaultAsync(ct);
        if (plan is null) return Fail(company, email, "no plan is configured for the trial");

        var slug = await Slugger.UniqueAsync(
            Data.DemoTenantSeed.KeepOutOfDemoNamespace(Slugger.Create(company, "workspace")),
            candidate => _db.Tenants.AnyAsync(t => t.Slug == candidate, ct));

        if (dryRun) return new WorkspaceOutcome(company, email, "would-create", slug, null);

        var now = DateTimeOffset.UtcNow;
        var trialEndsAt = now.AddDays(terms.Days);
        var tenant = new Tenant { Slug = slug, Name = company, Plan = plan.Code, IsActive = true };
        _db.Tenants.Add(tenant);
        await _db.SaveChangesAsync(ct);

        _db.Subscriptions.Add(new Subscription
        {
            TenantId = tenant.Id,
            PlanId = plan.Id,
            Status = SubscriptionStatus.Trialing,
            TrialEndsAt = trialEndsAt,
            StartedAt = now,
            CurrentPeriodStart = now,
            CurrentPeriodEnd = trialEndsAt,
            Amount = 0,
            Currency = "EGP"
        });
        await _db.SaveChangesAsync(ct);

        if (!await _roles.RoleExistsAsync("Admin"))
            await _roles.CreateAsync(new IdentityRole<Guid>("Admin") { Id = Guid.NewGuid() });

        var owner = new AppUser
        {
            TenantId = tenant.Id,
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = fullName,
            JobTitle = "Owner"
        };

        var result = await _users.CreateAsync(owner, password);
        if (!result.Succeeded)
        {
            // The workspace exists but its owner does not, which would leave a site nobody can sign in to.
            // Take the tenant and its subscription back out so a failed row leaves nothing behind.
            _db.Subscriptions.RemoveRange(_db.Subscriptions.IgnoreQueryFilters().Where(s => s.TenantId == tenant.Id));
            _db.Tenants.Remove(tenant);
            await _db.SaveChangesAsync(ct);
            return Fail(company, email, result.Errors.FirstOrDefault()?.Description ?? "the owner account was refused");
        }

        await _users.AddToRoleAsync(owner, "Admin");

        // Same structure signup gives a workspace: a page to hold the hero, the menu, the brand identity.
        await WorkspaceDefaults.ApplyAsync(_db, tenant.Id, company, owner.Id, fullName, ct);

        return new WorkspaceOutcome(company, email, "created", slug, null, email);
    }

    private static WorkspaceOutcome Fail(string company, string email, string reason) =>
        new(company, email, "failed", null, reason);

    private static bool LooksLikeEmail(string value) =>
        value.Length is > 3 and < 255
        && value.Count(c => c == '@') == 1
        && value.IndexOf('@') > 0
        && value.LastIndexOf('.') > value.IndexOf('@') + 1;

    /// <summary>
    /// Reads the CSV a spreadsheet exports: a header row is fine, quoting is honoured, a byte order mark is
    /// ignored, and columns are company, owner, email, password, plan. A missing password falls back to the
    /// default the caller supplies.
    /// </summary>
    public static List<WorkspaceRow> ParseCsv(string text)
    {
        var rows = new List<WorkspaceRow>();
        if (string.IsNullOrWhiteSpace(text)) return rows;

        foreach (var line in SplitLines(text.TrimStart('\uFEFF')))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = SplitCells(line);
            if (cells.Count == 0) continue;

            // A header row is a label, not a company.
            if (rows.Count == 0 && cells[0].Trim().Trim('"').ToLowerInvariant() is "company" or "companyname" or "company name" or "name")
                continue;

            string At(int index) => index < cells.Count ? cells[index].Trim().Trim('"') : string.Empty;
            rows.Add(new WorkspaceRow(At(0), At(1), At(2), At(3), At(4)));
        }

        return rows;
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private static List<string> SplitCells(string line)
    {
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(ch);
                }
                continue;
            }

            switch (ch)
            {
                case '"':
                    quoted = true;
                    break;
                case ',' or ';' or '\t':
                    cells.Add(current.ToString());
                    current.Clear();
                    break;
                default:
                    current.Append(ch);
                    break;
            }
        }

        cells.Add(current.ToString());
        return cells;
    }
}
