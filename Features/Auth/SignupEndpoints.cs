using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Auth;

public sealed record SignupRequest(string CompanyName, string FullName, string Email, string Password);

public sealed record SignupResult(string TenantSlug, string Email, string PlanCode, string Status, DateTimeOffset TrialEndsAt, int TrialDays);

/// <summary>
/// What a new workspace gets on the free trial, for the screens that show it before anyone has an account: the
/// landing page next to the signup entry, and the console's create dialog. It is the same read of the same
/// configuration that signup and the workspace factory use (<see cref="TrialTerms"/>), so the number promised and
/// the number granted cannot drift apart.
/// </summary>
public sealed record TrialOfferDto(string PlanCode, string PlanName, int TrialDays);

/// <summary>
/// Starts a new workspace on the trial: fourteen days on the Growth plan, no card, and nothing deleted when the
/// trial ends. The workspace, its first admin and the subscription are created together, so a trial never exists
/// without somewhere to live and a workspace never exists without a plan.
/// </summary>
public static class SignupEndpoints
{
    public static IEndpointRouteBuilder MapSignupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/auth/signup", async (SignupRequest request, AppDbContext db, UserManager<AppUser> users,
            RoleManager<IdentityRole<Guid>> roles, IConfiguration config, CancellationToken ct) =>
        {
            var errors = new FieldErrors()
                .Length("companyName", request.CompanyName, RuleSet.NameMin, RuleSet.NameMax)
                .Length("fullName", request.FullName, RuleSet.NameMin, RuleSet.NameMax)
                .Email("email", request.Email)
                .Custom("password", (request.Password?.Length ?? 0) < RuleSet.PasswordMin,
                    $"password must be at least {RuleSet.PasswordMin} characters.");
            if (errors.Any) return errors.Problem();

            var email = request.Email.Trim().ToLowerInvariant();
            if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email, ct))
                return new FieldErrors().Custom("email", true, "That email already has an account.").Problem();

            var terms = TrialTerms.From(config);
            var plan = await db.Plans.FirstOrDefaultAsync(p => p.Code == terms.PlanCode && p.IsActive, ct)
                       ?? await db.Plans.OrderBy(p => p.SortOrder).FirstOrDefaultAsync(ct);
            if (plan is null) return ApiResults.BadRequest("No plan is configured for the trial.");

            var trialDays = terms.Days;
            var slug = await Slugger.UniqueAsync(
                DemoTenantSeed.KeepOutOfDemoNamespace(Slugger.Create(request.CompanyName, "workspace")),
                candidate => db.Tenants.AnyAsync(t => t.Slug == candidate, ct));

            var tenant = new Tenant { Slug = slug, Name = request.CompanyName.Trim(), Plan = plan.Code, IsActive = true };
            db.Tenants.Add(tenant);
            await db.SaveChangesAsync(ct);

            var now = DateTimeOffset.UtcNow;
            var trialEndsAt = now.AddDays(trialDays);
            db.Subscriptions.Add(new Subscription
            {
                TenantId = tenant.Id,
                PlanId = plan.Id,
                Status = SubscriptionStatus.Trialing,
                TrialEndsAt = trialEndsAt,
                StartedAt = now,
                CurrentPeriodStart = now,
                CurrentPeriodEnd = trialEndsAt,
                Amount = 0, // no card up front, so nothing is charged while the trial runs
                Currency = "EGP"
            });
            await db.SaveChangesAsync(ct);

            if (!await roles.RoleExistsAsync("Admin"))
                await roles.CreateAsync(new IdentityRole<Guid>("Admin") { Id = Guid.NewGuid() });

            var owner = new AppUser
            {
                TenantId = tenant.Id,
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FullName = request.FullName.Trim(),
                JobTitle = "Owner"
            };
            var created = await users.CreateAsync(owner, request.Password!);
            if (!created.Succeeded)
                return new FieldErrors().Custom("password", true,
                    created.Errors.FirstOrDefault()?.Description ?? "That password was refused.").Problem();

            await users.AddToRoleAsync(owner, "Admin");

            // A workspace with no page cannot hold a hero, and the menu has nothing to point at: give it the
            // structure now, so the first thing the owner opens is editable.
            await WorkspaceDefaults.ApplyAsync(db, tenant.Id, request.CompanyName, owner.Id, request.FullName, ct);

            return Results.Created($"/api/tenants/{tenant.Slug}",
                new SignupResult(tenant.Slug, email, plan.Code, "trialing", trialEndsAt, trialDays));
        })
        .AllowAnonymous()
        .WithTags("Auth")
        .WithName("Signup")
        .RequireRateLimiting("signup");

        // Anonymous on purpose: the landing page asks this before anyone has signed up, and the console asks it
        // for the create dialog. Three fields, no identifiers, nothing that belongs to anyone.
        app.MapGet("/public/trial", async (AppDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var terms = TrialTerms.From(config);
            var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == terms.PlanCode && p.IsActive, ct)
                       ?? await db.Plans.AsNoTracking().OrderBy(p => p.SortOrder).FirstOrDefaultAsync(ct);

            return Results.Ok(new TrialOfferDto(plan?.Code ?? terms.PlanCode, plan?.Name ?? terms.PlanCode, terms.Days));
        })
        .AllowAnonymous()
        .WithTags("Auth")
        .WithName("TrialOffer")
        .RequireRateLimiting("public");

        return app;
    }
}
