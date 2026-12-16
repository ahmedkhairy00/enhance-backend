using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Email;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// A campaign addressed to named teams. Before this a campaign reached the whole workspace, or a manager's own team,
/// and a brokerage that works in teams had no way to write to one team's people and that team's clients.
///
/// <para>Asked of the send itself, on a real database, with a sender that records instead of mailing: the question is
/// who was written to, and how many times - not which route asked. The list is built when the send runs, so these
/// tests move people between teams after the campaign is written and expect the send to follow.</para>
/// </summary>
public sealed class CampaignTeamAudienceTests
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

    /// <summary>A campaign body carries no picture, so the store is never asked for anything.</summary>
    private sealed class NoStore : IStorageService
    {
        public string Provider => "none";
        public Task<string> SaveAsync(Stream content, string key, string contentType, CancellationToken ct = default) =>
            throw new InvalidOperationException("This test writes no media.");
        public Task<byte[]?> ReadAsync(string key, CancellationToken ct = default) =>
            throw new InvalidOperationException("This test reads no media.");
        public Task DeleteAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
        public string PublicUrl(string key) => key;
    }

    private sealed record Person(Guid Id, string Email);

    private sealed record Workspace(Guid TenantId, Guid AdminId, string AdminEmail, Guid TeamA, Guid TeamB,
        Person ManagerA, Person ManagerB, Person BrokerA, Person BrokerB);

    private static async Task<Workspace> BuildAsync(OwnershipHarness harness)
    {
        var tenantId = harness.CompanyA;
        using var db = harness.AsCompany(tenantId);

        foreach (var roleName in new[] { "Admin", "Sales", "Manager" })
            if (!db.Roles.Any(role => role.Name == roleName))
                db.Roles.Add(new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() });
        await db.SaveChangesAsync();

        async Task<Person> PersonAsync(string name, string roleName, Guid? teamId = null, bool isActive = true)
        {
            var user = new AppUser
            {
                TenantId = tenantId,
                UserName = $"{name.Replace(' ', '.').ToLowerInvariant()}@teams.local",
                Email = $"{name.Replace(' ', '.').ToLowerInvariant()}@teams.local",
                FullName = name,
                IsActive = isActive,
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
            return new Person(user.Id, user.Email!);
        }

        var admin = await PersonAsync("Admin One", "Admin");
        var managerA = await PersonAsync("Manager A", "Manager");
        var managerB = await PersonAsync("Manager B", "Manager");

        var teamA = new Team { TenantId = tenantId, Name = "Team A", ManagerUserId = managerA.Id };
        var teamB = new Team { TenantId = tenantId, Name = "Team B", ManagerUserId = managerB.Id };
        db.Teams.AddRange(teamA, teamB);
        await db.SaveChangesAsync();

        // The manager of A sits on B. He is the person a two-team target reaches twice, and he must still be written
        // to once: a target says who is asked, never how many times somebody hears from us.
        db.Users.First(u => u.Id == managerA.Id).TeamId = teamB.Id;
        db.Users.First(u => u.Id == managerB.Id).TeamId = teamB.Id;
        await db.SaveChangesAsync();

        var brokerA = await PersonAsync("Broker A", "Sales", teamA.Id);
        var brokerB = await PersonAsync("Broker B", "Sales", teamB.Id);

        return new Workspace(tenantId, admin.Id, admin.Email, teamA.Id, teamB.Id, managerA, managerB, brokerA, brokerB);
    }

    private static async Task<Lead> LeadAsync(OwnershipHarness harness, Guid tenantId, Guid ownerId, string name,
        string email)
    {
        using var db = harness.AsCompany(tenantId);
        var lead = new Lead
        {
            TenantId = tenantId,
            Name = name,
            Email = email,
            OwnerId = ownerId,
            Status = LeadStatus.New,
            NextStep = "Call the customer."
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();
        return lead;
    }

    private static async Task<EmailCampaign> CampaignAsync(OwnershipHarness harness, Workspace workspace,
        AudienceKind audience, params Guid[] teams)
    {
        using var db = harness.AsCompany(workspace.TenantId);
        var campaign = new EmailCampaign
        {
            TenantId = workspace.TenantId,
            Name = "Team letter",
            Subject = "A home worth the move",
            HtmlBody = "<p>Hello.</p>",
            Audience = audience,
            AudienceTeamIds = CampaignTarget.Format(teams),
            CreatedByUserId = workspace.AdminId,
            Status = CampaignStatus.Queued
        };
        db.EmailCampaigns.Add(campaign);
        await db.SaveChangesAsync();
        return campaign;
    }

    /// <summary>Runs the send the worker would run, through a sender that keeps what it was handed.</summary>
    private static async Task<Recorder> SendAsync(OwnershipHarness harness, Workspace workspace, Guid campaignId)
    {
        var recorder = new Recorder();
        using var db = harness.AsCompany(workspace.TenantId);
        var delivery = new CampaignDelivery(db, recorder, new NoStore(),
            new EmailOptions { Provider = "test", PublicApiUrl = "https://api.example" },
            NullLogger<CampaignDelivery>.Instance);
        await delivery.DeliverAsync(campaignId, CancellationToken.None);
        return recorder;
    }

    [Fact]
    public async Task A_team_target_reaches_that_team_s_people_and_their_clients_and_no_other_team_s()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        var clientA = await LeadAsync(harness, workspace.TenantId, workspace.BrokerA.Id, "Customer A", "customer.a@example.com");
        var clientB = await LeadAsync(harness, workspace.TenantId, workspace.BrokerB.Id, "Customer B", "customer.b@example.com");

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Everyone, workspace.TeamA);
        var sent = await SendAsync(harness, workspace, campaign.Id);

        var to = sent.Sent.Select(message => message.To).ToList();
        Assert.Contains(workspace.ManagerA.Email, to);   // the team's manager runs its book
        Assert.Contains(workspace.BrokerA.Email, to);    // and the broker is on it
        Assert.Contains(clientA.Email!, to);             // and the client is in its book
        Assert.DoesNotContain(workspace.BrokerB.Email, to);
        Assert.DoesNotContain(clientB.Email!, to);
        Assert.DoesNotContain(workspace.AdminEmail, to); // the admin did not ask to be mailed
    }

    [Fact]
    public async Task A_person_in_two_targeted_teams_is_written_to_once_and_a_client_in_both_books_once()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        // The same customer enquired about a unit in each team's book: two enquiries, one person.
        var first = await LeadAsync(harness, workspace.TenantId, workspace.BrokerA.Id, "Same Customer", "same@example.com");
        var second = await LeadAsync(harness, workspace.TenantId, workspace.BrokerB.Id, "Same Customer", "same@example.com");
        Assert.NotEqual(first.Id, second.Id);

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Everyone, workspace.TeamA, workspace.TeamB);
        var sent = await SendAsync(harness, workspace, campaign.Id);

        var to = sent.Sent.Select(message => message.To).ToList();
        // Manager A is the manager of team A and a member of team B, so both targets reach him: he hears once.
        Assert.Single(to, address => address == workspace.ManagerA.Email);
        // The customer holds an enquiry in each book: one message, not two.
        Assert.Single(to, address => address == "same@example.com");
        Assert.Equal(to.Count, to.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Somebody_switched_off_is_not_written_to_even_when_their_team_is_targeted()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        using (var db = harness.AsCompany(workspace.TenantId))
        {
            var broker = await db.Users.FirstAsync(user => user.Id == workspace.BrokerA.Id);
            broker.IsActive = false;
            await db.SaveChangesAsync();
        }

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Users, workspace.TeamA);
        var sent = await SendAsync(harness, workspace, campaign.Id);

        var to = sent.Sent.Select(message => message.To).ToList();
        Assert.DoesNotContain(workspace.BrokerA.Email, to);
        Assert.Contains(workspace.ManagerA.Email, to);
    }

    [Fact]
    public async Task Who_is_on_the_team_is_read_when_the_send_runs_and_not_when_the_campaign_was_written()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Users, workspace.TeamA);

        // Written after the draft: one person joins the team, one leaves it.
        Guid joined;
        using (var db = harness.AsCompany(workspace.TenantId))
        {
            var arrival = new AppUser
            {
                TenantId = workspace.TenantId,
                UserName = "joined@teams.local",
                Email = "joined@teams.local",
                FullName = "Joined Later",
                IsActive = true,
                TeamId = workspace.TeamA
            };
            db.Users.Add(arrival);
            await db.SaveChangesAsync();
            joined = arrival.Id;

            var leaving = await db.Users.FirstAsync(user => user.Id == workspace.BrokerA.Id);
            leaving.TeamId = workspace.TeamB;
            await db.SaveChangesAsync();
        }
        Assert.NotEqual(Guid.Empty, joined);

        var sent = await SendAsync(harness, workspace, campaign.Id);
        var to = sent.Sent.Select(message => message.To).ToList();

        Assert.Contains("joined@teams.local", to);
        Assert.DoesNotContain(workspace.BrokerA.Email, to);
    }

    [Fact]
    public async Task A_campaign_queued_before_teams_could_be_named_still_reaches_the_team_it_was_composed_for()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        using var db = harness.AsCompany(workspace.TenantId);
        var campaign = new EmailCampaign
        {
            TenantId = workspace.TenantId,
            Name = "Older letter",
            Subject = "Hello",
            HtmlBody = "<p>Hello.</p>",
            Audience = AudienceKind.Users,
            TeamId = workspace.TeamB,   // the record a send wrote before a target could name a team
            CreatedByUserId = workspace.AdminId,
            Status = CampaignStatus.Queued
        };
        db.EmailCampaigns.Add(campaign);
        await db.SaveChangesAsync();

        var sent = await SendAsync(harness, workspace, campaign.Id);
        var to = sent.Sent.Select(message => message.To).ToList();

        Assert.Contains(workspace.ManagerB.Email, to);
        Assert.DoesNotContain(workspace.BrokerA.Email, to);
    }

    [Fact]
    public async Task A_team_deleted_before_the_send_narrows_it_to_the_surviving_one_and_says_so()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Users, workspace.TeamA, workspace.TeamB);

        using (var db = harness.AsCompany(workspace.TenantId))
        {
            var gone = await db.Teams.FirstAsync(team => team.Id == workspace.TeamA);
            gone.DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        var sent = await SendAsync(harness, workspace, campaign.Id);
        var to = sent.Sent.Select(message => message.To).ToList();

        // The team that is gone contributes nobody. The campaign still reaches the team that survives, and no further.
        Assert.DoesNotContain(workspace.BrokerA.Email, to);
        Assert.Contains(workspace.ManagerB.Email, to);
        Assert.Contains(workspace.BrokerB.Email, to);

        using var check = harness.AsCompany(workspace.TenantId);
        var after = await check.EmailCampaigns.AsNoTracking().FirstAsync(row => row.Id == campaign.Id);
        Assert.NotNull(after.StatusReason);
        Assert.Contains("no longer exist", after.StatusReason!);
        // What it actually used is what the record now says, not a team that is gone.
        Assert.Equal(new[] { workspace.TeamB }, CampaignTarget.Parse(after.AudienceTeamIds));
    }

    [Fact]
    public async Task A_target_whose_teams_are_all_gone_sends_to_nobody_and_records_why()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Users, workspace.TeamA, workspace.TeamB);

        using (var db = harness.AsCompany(workspace.TenantId))
        {
            foreach (var id in new[] { workspace.TeamA, workspace.TeamB })
                (await db.Teams.FirstAsync(team => team.Id == id)).DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        var sent = await SendAsync(harness, workspace, campaign.Id);

        // The one thing this must never do is read as "no target, so mail the whole workspace".
        Assert.Empty(sent.Sent);

        using var check = harness.AsCompany(workspace.TenantId);
        var after = await check.EmailCampaigns.AsNoTracking().FirstAsync(row => row.Id == campaign.Id);
        Assert.Equal(CampaignStatus.Failed, after.Status);
        Assert.Equal(0, after.TotalCount);
        Assert.False(string.IsNullOrWhiteSpace(after.StatusReason));
        Assert.Contains("nothing was sent", after.StatusReason!);
    }

    [Fact]
    public async Task A_campaign_with_no_target_at_all_still_reaches_the_whole_workspace()
    {
        await using var harness = new OwnershipHarness();
        var workspace = await BuildAsync(harness);

        var campaign = await CampaignAsync(harness, workspace, AudienceKind.Users);
        Assert.Null(campaign.AudienceTeamIds);

        var sent = await SendAsync(harness, workspace, campaign.Id);
        var to = sent.Sent.Select(message => message.To).ToList();

        // No target is the whole workspace, which is what a campaign always meant and is not a fault.
        Assert.Contains(workspace.AdminEmail, to);
        Assert.Contains(workspace.BrokerA.Email, to);
        Assert.Contains(workspace.BrokerB.Email, to);

        using var check = harness.AsCompany(workspace.TenantId);
        var after = await check.EmailCampaigns.AsNoTracking().FirstAsync(row => row.Id == campaign.Id);
        Assert.Null(after.StatusReason);
    }
}
