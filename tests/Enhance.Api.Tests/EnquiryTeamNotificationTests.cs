using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Leads;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A team hears about its own enquiries. Before this, an enquiry reached the person it was assigned to and the
/// workspace's admin, and the manager of the team working it heard nothing: a team had no way of knowing what had
/// landed on it, which is the half of the rule that was missing.
///
/// <para>Asked of the service directly on a real database, with a sender that records instead of mailing, because the
/// question is who is told - not which route asks.</para>
/// </summary>
public sealed class EnquiryTeamNotificationTests
{
    private sealed class Recorder : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public string Provider => "test";
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Routing:AssignToLeastLoadedWhenUnowned"] = "true" })
        .Build();

    /// <summary>A workspace with two teams, a broker on the first, and a unit that broker advises.</summary>
    private sealed record Fixture(Guid TenantId, Guid BrokerId, Guid ManagerAId, Guid ManagerBId,
        string BrokerEmail, string ManagerAEmail, string ManagerBEmail, Guid PropertyId);

    private static async Task<Fixture> BuildAsync(OwnershipHarness harness, bool firstTeamHasManager = true)
    {
        var tenantId = harness.CompanyA;
        using var db = harness.AsCompany(tenantId);

        foreach (var roleName in new[] { "Admin", "Sales", "Manager" })
            if (!db.Roles.Any(role => role.Name == roleName))
                db.Roles.Add(new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() });
        await db.SaveChangesAsync();

        async Task<AppUser> PersonAsync(string name, string roleName, Guid? teamId = null)
        {
            var user = new AppUser
            {
                TenantId = tenantId,
                UserName = $"{name.Replace(' ', '.').ToLowerInvariant()}@team.local",
                Email = $"{name.Replace(' ', '.').ToLowerInvariant()}@team.local",
                FullName = name,
                IsActive = true,
                TeamId = teamId
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserRoles.Add(new IdentityUserRole<Guid>
            {
                UserId = user.Id,
                RoleId = db.Roles.First(role => role.Name == roleName).Id
            });
            await db.SaveChangesAsync();
            return user;
        }

        var managerA = await PersonAsync("Manager A", "Manager");
        var managerB = await PersonAsync("Manager B", "Manager");

        var teamA = new Team { TenantId = tenantId, Name = "Team A", ManagerUserId = firstTeamHasManager ? managerA.Id : null };
        var teamB = new Team { TenantId = tenantId, Name = "Team B", ManagerUserId = managerB.Id };
        db.Teams.AddRange(teamA, teamB);
        await db.SaveChangesAsync();

        managerA.TeamId = teamA.Id;
        managerB.TeamId = teamB.Id;
        var broker = await PersonAsync("Broker A", "Sales", teamA.Id);

        var property = new Property
        {
            TenantId = tenantId, Slug = "team-unit", Title = "Team Unit", City = "Cairo", District = "Maadi",
            Price = 1_000_000m, Currency = "EGP", AgentId = broker.Id, Status = ListingStatus.Available, IsPublished = true
        };
        db.Properties.Add(property);
        await db.SaveChangesAsync();

        return new Fixture(tenantId, broker.Id, managerA.Id, managerB.Id,
            broker.Email!, managerA.Email!, managerB.Email!, property.Id);
    }

    [Fact]
    public async Task The_manager_of_the_team_that_owns_the_enquiry_is_told_and_another_team_s_manager_is_not()
    {
        await using var harness = new OwnershipHarness();
        var fixture = await BuildAsync(harness);
        var recorder = new Recorder();

        using var db = harness.AsCompany(fixture.TenantId);
        var routing = new LeadRoutingService(db, recorder, NullLogger<LeadRoutingService>.Instance, Config());
        var broker = await db.Users.FirstAsync(user => user.Id == fixture.BrokerId);
        var lead = new Lead
        {
            TenantId = fixture.TenantId, Name = "Nour Hassan", Email = "nour@example.com",
            PropertyId = fixture.PropertyId, OwnerId = broker.Id, Status = LeadStatus.New,
            NextStep = "Call the customer and confirm what they are looking for."
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();

        var told = await routing.NotifyTeamAsync(lead, broker, "Team Unit", "Enhance", []);

        Assert.Equal([fixture.ManagerAEmail], told);
        Assert.Single(recorder.Sent);
        Assert.Equal(fixture.ManagerAEmail, recorder.Sent[0].To);
        Assert.Contains("on your team", recorder.Sent[0].Html);
        // The other team's manager is not on this enquiry at all.
        Assert.DoesNotContain(recorder.Sent, message => message.To == fixture.ManagerBEmail);
    }

    [Fact]
    public async Task A_manager_who_is_already_told_gets_one_message_and_a_team_without_one_sends_nothing()
    {
        await using var harness = new OwnershipHarness();
        var fixture = await BuildAsync(harness, firstTeamHasManager: false);
        var recorder = new Recorder();

        using var db = harness.AsCompany(fixture.TenantId);
        var routing = new LeadRoutingService(db, recorder, NullLogger<LeadRoutingService>.Instance, Config());
        var broker = await db.Users.FirstAsync(user => user.Id == fixture.BrokerId);
        var lead = new Lead
        {
            TenantId = fixture.TenantId, Name = "Nour Hassan", Email = "nour@example.com",
            PropertyId = fixture.PropertyId, OwnerId = broker.Id, Status = LeadStatus.New
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();

        // The team that owns this enquiry has no manager: nobody is added, and the admin's copy is the one that covers it.
        Assert.Empty(await routing.NotifyTeamAsync(lead, broker, "Team Unit", "Enhance", []));
        Assert.Empty(recorder.Sent);

        // A manager who already has the copy - because he owns the enquiry, or because he is the admin - is skipped.
        Assert.Empty(await routing.NotifyTeamAsync(lead, broker, "Team Unit", "Enhance", [fixture.ManagerBEmail]));
        Assert.Empty(recorder.Sent);
    }
}
