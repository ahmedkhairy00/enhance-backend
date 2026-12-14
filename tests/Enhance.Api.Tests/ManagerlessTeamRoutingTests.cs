using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Leads;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A team that owns a unit, has no manager, and nobody on it free to take the work. The enquiry goes to the admin
/// rather than to a broker in another team: the admin is told about every enquiry anyway, so a team without a manager
/// loses nothing, and one team's enquiries never end up on another team's desk.
///
/// <para>This asks the resolver directly, on a real database with the real model, because the state it describes - a
/// team whose only member has been switched off - is awkward to build through HTTP and the question is about the rule,
/// not the route.</para>
/// </summary>
public sealed class ManagerlessTeamRoutingTests
{
    private sealed class NoMail : IEmailSender
    {
        public string Provider => "test";
        public Task SendAsync(EmailMessage message, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Routing:AssignToLeastLoadedWhenUnowned"] = "true"
        })
        .Build();

    [Fact]
    public async Task A_team_with_no_manager_hands_the_enquiry_to_the_admin()
    {
        await using var harness = new OwnershipHarness();
        var tenantId = harness.CompanyA;

        Guid adminId, salesId, teamId, projectId;
        using (var db = harness.AsCompany(tenantId))
        {
            foreach (var roleName in new[] { "Admin", "Sales" })
                if (!db.Roles.Any(role => role.Name == roleName))
                    db.Roles.Add(new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() });
            await db.SaveChangesAsync();

            var adminRoleId = db.Roles.First(role => role.Name == "Admin").Id;
            var salesRoleId = db.Roles.First(role => role.Name == "Sales").Id;

            var admin = new AppUser { TenantId = tenantId, UserName = "admin@managerless.local",
                Email = "admin@managerless.local", FullName = "The Admin", IsActive = true };
            var sales = new AppUser { TenantId = tenantId, UserName = "sales@managerless.local",
                Email = "sales@managerless.local", FullName = "The Broker", IsActive = false };
            db.Users.AddRange(admin, sales);
            await db.SaveChangesAsync();
            adminId = admin.Id;
            salesId = sales.Id;

            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = admin.Id, RoleId = adminRoleId });
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = sales.Id, RoleId = salesRoleId });

            // The team the unit's development belongs to, with nobody managing it.
            var team = new Team { TenantId = tenantId, Name = "Unowned Team", ManagerUserId = null, IsActive = true };
            db.Teams.Add(team);
            await db.SaveChangesAsync();
            teamId = team.Id;

            sales.TeamId = team.Id;

            var project = new Project
            {
                TenantId = tenantId, Slug = "managerless-project", Name = "Managerless Development",
                City = "Cairo", District = "Maadi", OwnerId = sales.Id, IsPublished = true
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        using (var db = harness.AsCompany(tenantId))
        {
            var routing = new LeadRoutingService(db, new NoMail(), NullLogger<LeadRoutingService>.Instance, Config());
            var (owner, reason) = await routing.PickOwnerAsync(null, projectId);

            Assert.NotNull(owner);
            Assert.Equal(adminId, owner!.Id);
            Assert.NotEqual(salesId, owner.Id);
            Assert.Contains("has no manager", reason);
        }
    }
}
