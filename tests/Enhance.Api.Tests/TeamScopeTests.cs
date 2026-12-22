using System.Globalization;
using System.Net;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step two of teams: the boundary itself, asked over HTTP the way the screens ask it. A manager reads their own
/// team and no other, a broker reads their own book, an admin reads everything, and a workspace that has no team yet
/// answers exactly as it did before teams existed - one team, which is what the product was.
///
/// The tests run in a workspace of their own, made here by signup. A team is what switches scoping on for a whole
/// workspace, so a team made in a shared one would change every other test's answer for as long as it exists; a
/// workspace nobody else touches can have the boundary switched on and off freely. Its people are made once for this
/// class, because a workspace has a user limit and every test here needs the same colleagues.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TeamScopeTests
{
    private sealed record Fixture(string Slug, string Token, Guid TenantId, Guid PropertyId,
        Guid ManagerA, string ManagerAToken, Guid ManagerB, string ManagerBToken,
        Guid BrokerA, string BrokerAToken, Guid BrokerB, Guid BrokerNowhere);

    private static Fixture? _fixture;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ApiFactory _factory;

    public TeamScopeTests(ApiFactory factory) => _factory = factory;

    private async Task<Fixture> FixtureAsync(Api api)
    {
        if (_fixture is { } ready) return ready;
        await Gate.WaitAsync();
        try
        {
            if (_fixture is { } again) return again;

            var company = $"Team Scope {Guid.NewGuid():N}"[..24];
            var ownerEmail = $"owner-{Guid.NewGuid():N}@scope.local";
            var signup = await api.PostAsync("/api/auth/signup",
                new { companyName = company, fullName = "Scope Owner", email = ownerEmail, password = ApiFactory.MemberPassword });
            Assert.True(signup.IsSuccessStatusCode, await signup.TextAsync());
            var slug = (await signup.BodyAsync()).GetProperty("tenantSlug").GetString()!;

            var login = await (await api.PostAsync("/api/auth/login",
                new { email = ownerEmail, password = ApiFactory.MemberPassword }, null, slug)).BodyAsync();
            var token = login.GetProperty("token").GetString()!;
            var me = await (await api.GetAsync("/api/auth/me", token, slug)).BodyAsync();
            var tenantId = me.GetProperty("tenant").GetProperty("id").GetGuid();

            // A workspace now starts with one team, managed by the person who signed for it. This scenario is about
            // what happens when teams are created by hand, so the starting one is removed and the workspace begins
            // where it used to begin: with nobody in a team.
            var starting = await (await api.GetAsync("/api/admin/teams", token, slug)).BodyAsync();
            foreach (var team in starting.EnumerateArray())
                Assert.True((await api.DeleteAsync($"/api/admin/teams/{team.GetProperty("id").GetGuid()}", token, slug))
                    .IsSuccessStatusCode);

            var property = await api.PostAsync("/api/admin/properties", new
            {
                title = "Scope Villa", description = "A villa in the scope workspace", type = "villa",
                status = "available", price = 1_000_000m, currency = "EGP", bedrooms = 3, bathrooms = 2,
                areaSqm = 200.0, city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false,
                features = new[] { "Garden" }
            }, token, slug);
            Assert.True(property.IsSuccessStatusCode, await property.TextAsync());
            var propertyId = (await property.BodyAsync()).GetProperty("id").GetGuid();

            var managerA = await PersonAsync(api, slug, token, "Manager", "manager-a");
            var managerB = await PersonAsync(api, slug, token, "Manager", "manager-b");
            var brokerA = await PersonAsync(api, slug, token, "Sales", "broker-a");
            var brokerB = await PersonAsync(api, slug, token, "Sales", "broker-b");
            var nowhere = await PersonAsync(api, slug, token, "Sales", "broker-none");

            _fixture = new Fixture(slug, token, tenantId, propertyId,
                managerA.Id, managerA.Token, managerB.Id, managerB.Token, brokerA.Id, brokerA.Token, brokerB.Id,
                nowhere.Id);
            return _fixture;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Guid Id, string Token, string FullName)> PersonAsync(Api api, string slug, string adminToken,
        string role, string tag)
    {
        var email = $"{tag}@{Guid.NewGuid().ToString("N")[..8]}.scope.local";
        var fullName = $"Scope {tag}";
        var created = await api.PostAsync("/api/admin/users",
            new { email, fullName, password = ApiFactory.MemberPassword, role }, adminToken, slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var login = await (await api.PostAsync("/api/auth/login",
            new { email, password = ApiFactory.MemberPassword }, null, slug)).BodyAsync();
        return (id, login.GetProperty("token").GetString()!, fullName);
    }

    private async Task<Guid> TeamAsync(Api api, Fixture workspace, string name, Guid managerId)
    {
        var response = await api.PostAsync("/api/admin/teams", new { name, managerUserId = managerId },
            workspace.Token, workspace.Slug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var id = (await response.BodyAsync()).GetProperty("id").GetGuid();
        // A team switches scoping on for the whole workspace, so a test must not leave one behind.
        api.TrackTeam(id, workspace.Token, workspace.Slug);
        return id;
    }

    private async Task MoveAsync(Api api, Fixture workspace, Guid userId, Guid? teamId)
    {
        var response = await api.PutAsync($"/api/admin/users/{userId}/team", new { teamId }, workspace.Token,
            workspace.Slug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
    }

    private async Task<List<Guid>> TeamIdsAsync(Api api, Fixture workspace)
    {
        var response = await api.GetAsync("/api/admin/teams", workspace.Token, workspace.Slug);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
    }

    /// <summary>An appointment three days out, written straight to the database so the test does not race a slot.</summary>
    private async Task<Guid> SeedAppointmentAsync(Fixture workspace, Guid? ownerId, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var viewing = new Viewing
        {
            TenantId = workspace.TenantId,
            PropertyId = workspace.PropertyId,
            Name = name,
            Email = $"scope-{Guid.NewGuid():N}@example.com",
            StartsAt = DateTimeOffset.UtcNow.AddDays(3),
            DurationMinutes = 60,
            Status = ViewingStatus.Requested,
            OwnerId = ownerId
        };
        db.Viewings.Add(viewing);
        await db.SaveChangesAsync();
        return viewing.Id;
    }

    /// <summary>An appointment with the customer's enquiry attached, the way a real booking carries one.</summary>
    private async Task<Guid> SeedAppointmentWithLeadAsync(Fixture workspace, Guid ownerId, Guid leadId, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var viewing = new Viewing
        {
            TenantId = workspace.TenantId,
            PropertyId = workspace.PropertyId,
            LeadId = leadId,
            Name = name,
            Email = $"take-{Guid.NewGuid():N}@example.com",
            StartsAt = DateTimeOffset.UtcNow.AddDays(4),
            DurationMinutes = 60,
            Status = ViewingStatus.Confirmed,
            OwnerId = ownerId
        };
        db.Viewings.Add(viewing);
        await db.SaveChangesAsync();
        return viewing.Id;
    }

    /// <summary>A unit in the fixture workspace, worked by the person named, so "the team that owns the unit" is real.</summary>
    private async Task<Guid> UnitAsync(Api api, Fixture workspace, Guid? agentId, string title)
    {
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title, description = "A unit for the scope tests", type = "apartment", status = "available",
            price = 900_000m, currency = "EGP", bedrooms = 2, bathrooms = 1, areaSqm = 120.0, city = "Cairo",
            district = "New Cairo", isPublished = true, isFeatured = false, features = new[] { "Balcony" }
        }, workspace.Token, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        if (agentId is { } agent)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var property = await db.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == id);
            property.AgentId = agent;
            await db.SaveChangesAsync();
        }

        return id;
    }

    /// <summary>An enquiry written straight to the database, so the test says exactly who owns it.</summary>
    private async Task<Guid> SeedLeadAsync(Fixture workspace, Guid? ownerId, Guid? propertyId, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var lead = new Lead
        {
            TenantId = workspace.TenantId,
            Name = name,
            Email = $"lead-{Guid.NewGuid():N}@example.com",
            Source = "test",
            Status = LeadStatus.New,
            OwnerId = ownerId,
            AssignedAt = ownerId is null ? null : DateTimeOffset.UtcNow,
            PropertyId = propertyId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();
        return lead.Id;
    }

    /// <summary>A contract written straight to the database, so the test says exactly who owns it and on which unit.</summary>
    private async Task<Guid> SeedContractAsync(Fixture workspace, Guid? ownerId, Guid propertyId, Guid createdBy,
        string reference)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            TenantId = workspace.TenantId,
            ReferenceNumber = reference,
            PropertyId = propertyId,
            OwnerId = ownerId,
            CreatedByUserId = createdBy,
            Type = ContractType.Sale,
            Status = ContractStatus.Draft,
            IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            SellerName = "Enhance",
            BuyerName = "Scope Buyer",
            TotalAmount = 2_000_000m,
            Currency = "EGP"
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    /// <summary>An enquiry with the dates the chart reads: when it arrived and when it closed.</summary>
    private async Task<Guid> SeedClosedLeadAsync(Fixture workspace, DateTimeOffset createdAt, DateTimeOffset closedAt)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var lead = new Lead
        {
            TenantId = workspace.TenantId,
            Name = "Chart closed",
            Email = $"closed-{Guid.NewGuid():N}@example.com",
            Source = "test",
            Status = LeadStatus.Closed,
            CreatedAt = createdAt,
            ClosedAt = closedAt
        };
        db.Leads.Add(lead);
        await db.SaveChangesAsync();
        return lead.Id;
    }

    private async Task<string> LeadEmailAsync(Fixture workspace, Guid leadId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Leads.IgnoreQueryFilters().AsNoTracking().Where(row => row.Id == leadId)
            .Select(row => row.Email).FirstAsync();
    }

    private static string Kpi(JsonElement report, string key) =>
        report.GetProperty("kpis").EnumerateArray()
            .First(kpi => kpi.GetProperty("key").GetString() == key).GetProperty("value").GetString()!;

    private static List<Guid> Leads(JsonElement body) =>
        body.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();

    private static string Range()
    {
        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)).ToString("yyyy-MM-dd");
        var to = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)).ToString("yyyy-MM-dd");
        return $"/api/admin/appointments?from={from}&to={to}";
    }

    private static List<Guid> Appointments(JsonElement body) =>
        body.GetProperty("days").EnumerateArray()
            .SelectMany(day => day.GetProperty("appointments").EnumerateArray())
            .Select(appointment => appointment.GetProperty("id").GetGuid())
            .ToList();

    [Fact]
    public async Task The_first_team_is_what_switches_scoping_on_and_removing_it_switches_it_back_off()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        // A workspace with no teams is one team. This is also where a team leaked by an earlier test would show up:
        // everything below reads differently the moment one exists.
        Assert.Empty(await TeamIdsAsync(api, workspace));

        var brokerAsAppointment = await SeedAppointmentAsync(workspace, workspace.BrokerA, "A visitor");
        var brokerBsAppointment = await SeedAppointmentAsync(workspace, workspace.BrokerB, "B visitor");
        var unteamedAppointment = await SeedAppointmentAsync(workspace, workspace.BrokerNowhere, "Nobody's visitor");

        // Before any team exists the manager reads the whole workspace, exactly as before teams were added.
        var before = await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var beforeBody = await before.BodyAsync();
        Assert.True(beforeBody.GetProperty("canSeeEveryone").GetBoolean());
        Assert.Contains(brokerBsAppointment, Appointments(beforeBody));

        var teamA = await TeamAsync(api, workspace, "Agency A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Agency B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        // A team exists now, so the boundary is on: the same manager reads their own team and nothing else. The
        // wider view they still hold is their team, which is why the flag stays true and the rows are the proof.
        var after = await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        var body = await after.BodyAsync();

        var ids = Appointments(body);
        Assert.Contains(brokerAsAppointment, ids);
        Assert.DoesNotContain(brokerBsAppointment, ids);
        // A broker on no team belongs to no manager's desk either.
        Assert.DoesNotContain(unteamedAppointment, ids);

        // The roster is the team, so the other team's broker is not even named.
        var brokers = body.GetProperty("brokers").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(workspace.BrokerA, brokers);
        Assert.Contains(workspace.ManagerA, brokers);
        Assert.DoesNotContain(workspace.BrokerB, brokers);
        Assert.DoesNotContain(workspace.BrokerNowhere, brokers);

        // Asking for the other team's broker by id is refused rather than answered empty.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync($"{Range()}&brokerId={workspace.BrokerB}", workspace.ManagerAToken, workspace.Slug))
                .StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"{Range()}&brokerId={workspace.BrokerA}", workspace.ManagerAToken, workspace.Slug))
                .StatusCode);

        // The admin is never scoped by a team.
        var admin = await api.GetAsync(Range(), workspace.Token, workspace.Slug);
        var adminBody = await admin.BodyAsync();
        Assert.True(adminBody.GetProperty("canSeeEveryone").GetBoolean());
        Assert.Contains(brokerBsAppointment, Appointments(adminBody));

        // Remove the teams and the workspace is one team again, which is the same answer as before they existed.
        foreach (var id in new[] { teamA, teamB })
            Assert.Equal(HttpStatusCode.NoContent,
                (await api.DeleteAsync($"/api/admin/teams/{id}", workspace.Token, workspace.Slug)).StatusCode);

        var restored = await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug);
        var restoredBody = await restored.BodyAsync();
        Assert.True(restoredBody.GetProperty("canSeeEveryone").GetBoolean());
        Assert.Contains(brokerBsAppointment, Appointments(restoredBody));
    }

    [Fact]
    public async Task A_manager_with_no_team_reads_only_their_own_book_while_teams_exist()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var team = await TeamAsync(api, workspace, "Somebody else's team", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerB, team);

        var ownAppointment = await SeedAppointmentAsync(workspace, workspace.ManagerA, "Mine");
        var theirAppointment = await SeedAppointmentAsync(workspace, workspace.BrokerB, "Theirs");

        var response = await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.BodyAsync();

        // Holding the privilege is not the same as having a team: with no team, the manager's own book is the answer.
        Assert.False(body.GetProperty("canSeeEveryone").GetBoolean());
        var ids = Appointments(body);
        Assert.Contains(ownAppointment, ids);
        Assert.DoesNotContain(theirAppointment, ids);
    }

    [Fact]
    public async Task The_privilege_is_switched_off_for_managers_and_their_team_shuts_with_it()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var team = await TeamAsync(api, workspace, "Shut team", workspace.ManagerA);
        await MoveAsync(api, workspace, workspace.BrokerA, team);
        var brokersAppointment = await SeedAppointmentAsync(workspace, workspace.BrokerA, "Team visitor");

        var open = await (await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.Contains(brokersAppointment, Appointments(open));

        // The team is the ceiling, not the grant. Turned off, a manager reads their own book, so a workspace that
        // withdraws the team calendar from managers still gets the answer it got before teams existed.
        var off = await api.PutAsync("/api/admin/permissions/role/Manager/admin.appointments.all",
            new { isVisible = false }, workspace.Token, workspace.Slug);
        Assert.True(off.IsSuccessStatusCode, await off.TextAsync());
        try
        {
            var shut = await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug);
            Assert.Equal(HttpStatusCode.OK, shut.StatusCode);
            var shutBody = await shut.BodyAsync();
            Assert.False(shutBody.GetProperty("canSeeEveryone").GetBoolean());
            Assert.DoesNotContain(brokersAppointment, Appointments(shutBody));

            // The team's list answers the same way, so a screen cannot be the way around the switch.
            var list = await api.GetAsync("/api/admin/viewings", workspace.ManagerAToken, workspace.Slug);
            var listed = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
            Assert.DoesNotContain(brokersAppointment, listed);
        }
        finally
        {
            // Removing the row hands the role back its default, which is on for a manager.
            var back = await api.DeleteAsync("/api/admin/permissions/role/Manager/admin.appointments.all",
                workspace.Token, workspace.Slug);
            Assert.True(back.IsSuccessStatusCode, await back.TextAsync());
        }

        var reopened = await (await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.Contains(brokersAppointment, Appointments(reopened));
    }

    [Fact]
    public async Task The_viewings_list_and_the_sales_desk_answer_the_same_boundary_as_the_calendar()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Desk A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Desk B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var brokerAsViewing = await SeedAppointmentAsync(workspace, workspace.BrokerA, "A visitor");
        var brokerBsViewing = await SeedAppointmentAsync(workspace, workspace.BrokerB, "B visitor");

        // The list is the same answer as the calendar: the team's rows, and no other team's.
        var list = await api.GetAsync("/api/admin/viewings", workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listed = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(brokerAsViewing, listed);
        Assert.DoesNotContain(brokerBsViewing, listed);

        // An id from before the boundary moved is not enough to reach across it.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PatchAsync($"/api/admin/viewings/{brokerBsViewing}/status", new { status = "confirmed" },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);

        // And the desk a manager may open is the same set of people.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/sales/workspace?ownerId={workspace.BrokerA}", workspace.ManagerAToken,
                workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync($"/api/sales/workspace?ownerId={workspace.BrokerB}", workspace.ManagerAToken,
                workspace.Slug)).StatusCode);

        // The admin reads both teams' rows, because a team never narrows the admin.
        var adminList = await api.GetAsync("/api/admin/viewings", workspace.Token, workspace.Slug);
        var adminIds = (await adminList.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(brokerAsViewing, adminIds);
        Assert.Contains(brokerBsViewing, adminIds);
    }

    [Fact]
    public async Task Moving_a_person_between_teams_moves_what_their_manager_sees_on_the_next_request()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Move A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Move B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);

        var appointment = await SeedAppointmentAsync(workspace, workspace.BrokerA, "Moving visitor");

        var withA = await (await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.Contains(appointment, Appointments(withA));
        var withB = await (await api.GetAsync(Range(), workspace.ManagerBToken, workspace.Slug)).BodyAsync();
        Assert.DoesNotContain(appointment, Appointments(withB));

        // The move is one column on the person: the next request from each manager already reads the new team.
        await MoveAsync(api, workspace, workspace.BrokerA, teamB);

        var afterA = await (await api.GetAsync(Range(), workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.DoesNotContain(appointment, Appointments(afterA));
        var afterB = await (await api.GetAsync(Range(), workspace.ManagerBToken, workspace.Slug)).BodyAsync();
        Assert.Contains(appointment, Appointments(afterB));

        // The book travelled with the person, and so did the desk the old manager could open.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.GetAsync($"/api/sales/workspace?ownerId={workspace.BrokerA}", workspace.ManagerAToken,
                workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/sales/workspace?ownerId={workspace.BrokerA}", workspace.ManagerBToken,
                workspace.Slug)).StatusCode);
    }

    [Fact]
    public async Task A_manager_reads_their_team_s_enquiries_and_hands_work_out_inside_it()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Enquiry A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Enquiry B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        // A unit team A works, with an enquiry on it nobody has picked up yet.
        var unitA = await UnitAsync(api, workspace, workspace.BrokerA, "Unit A");
        var brokerAsLead = await SeedLeadAsync(workspace, workspace.BrokerA, unitA, "A customer");
        var waitingLead = await SeedLeadAsync(workspace, null, unitA, "Waiting customer");
        var brokerBsLead = await SeedLeadAsync(workspace, workspace.BrokerB, null, "B customer");

        // The list: the team's enquiries, plus the ones nobody owns yet on the units the team works.
        var board = await api.GetAsync("/api/admin/leads?pageSize=100", workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, board.StatusCode);
        var listed = Leads(await board.BodyAsync());
        Assert.Contains(brokerAsLead, listed);
        Assert.Contains(waitingLead, listed);
        Assert.DoesNotContain(brokerBsLead, listed);

        // A broker reads their own book and not the unowned enquiry, which belongs to whoever can assign it.
        var brokerBoard = await (await api.GetAsync("/api/admin/leads?pageSize=100", workspace.BrokerAToken,
            workspace.Slug)).BodyAsync();
        var brokerListed = Leads(brokerBoard);
        Assert.Contains(brokerAsLead, brokerListed);
        Assert.DoesNotContain(waitingLead, brokerListed);
        Assert.DoesNotContain(brokerBsLead, brokerListed);

        // The routing board a manager hands work out from is their team's, rows and counters alike.
        var routing = await (await api.GetAsync("/api/admin/leads/routing", workspace.ManagerAToken, workspace.Slug))
            .BodyAsync();
        var rows = routing.GetProperty("team").EnumerateArray().Select(row => row.GetProperty("ownerId").GetGuid())
            .ToList();
        Assert.Contains(workspace.ManagerA, rows);
        Assert.Contains(workspace.BrokerA, rows);
        Assert.DoesNotContain(workspace.BrokerB, rows);
        Assert.Equal(1, routing.GetProperty("unassigned").GetInt32());

        // Handing out is inside the team: to a colleague yes, to another team's broker no.
        Assert.Equal(HttpStatusCode.OK,
            (await api.PutAsync($"/api/admin/leads/{waitingLead}/owner", new { ownerId = workspace.BrokerA },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/admin/leads/{brokerAsLead}/owner", new { ownerId = workspace.BrokerB },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);

        // And another team's enquiry is not there to work at all.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PatchAsync($"/api/admin/leads/{brokerBsLead}/status", new { status = "contacted" },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);

        // The admin reads and hands out across both teams.
        var adminBoard = await (await api.GetAsync("/api/admin/leads?pageSize=100", workspace.Token, workspace.Slug))
            .BodyAsync();
        Assert.Contains(brokerBsLead, Leads(adminBoard));
        Assert.Equal(HttpStatusCode.OK,
            (await api.PutAsync($"/api/admin/leads/{brokerBsLead}/owner", new { ownerId = workspace.BrokerA },
                workspace.Token, workspace.Slug)).StatusCode);
    }

    [Fact]
    public async Task An_enquiry_that_names_no_unit_goes_to_a_broker_even_once_the_workspace_has_teams()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        // No team yet: the workspace is one team, so the enquiry goes into the rotation as it always did.
        var before = await api.PostAsync("/api/leads", new { name = "Visitor One", email = "one@example.com" },
            null, workspace.Slug);
        Assert.Equal(HttpStatusCode.Created, before.StatusCode);
        var beforeOwner = (await before.BodyAsync()).GetProperty("owner").GetString();
        Assert.False(string.IsNullOrWhiteSpace(beforeOwner));
        Assert.NotEqual("Scope Owner", beforeOwner);

        var team = await TeamAsync(api, workspace, "Routing team", workspace.ManagerA);
        await MoveAsync(api, workspace, workspace.BrokerA, team);

        // With a team in the workspace and no unit on the enquiry, no team owns it. It still goes to a broker: the
        // least busy one across the workspace, never to the owner. This is the rule that was changed, and the
        // reason string says which pool chose the person.
        var after = await api.PostAsync("/api/leads", new { name = "Visitor Two", email = "two@example.com" },
            null, workspace.Slug);
        Assert.Equal(HttpStatusCode.Created, after.StatusCode);
        var afterOwner = (await after.BodyAsync()).GetProperty("owner").GetString();
        Assert.NotEqual("Scope Owner", afterOwner);
        Assert.False(string.IsNullOrWhiteSpace(afterOwner));

        var listed = await (await api.GetAsync("/api/admin/leads?pageSize=50", workspace.Token, workspace.Slug)).BodyAsync();
        var routed = listed.GetProperty("items").EnumerateArray()
            .First(l => (l.GetProperty("name").GetString() ?? string.Empty) == "Visitor Two");
        Assert.Contains("across the workspace", routed.GetProperty("routingReason").GetString());
    }

    [Fact]
    public async Task Emptying_an_account_leaves_its_enquiries_with_its_own_team()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Handover A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Handover B", workspace.ManagerB);
        var leaving = await PersonAsync(api, workspace.Slug, workspace.Token, "Sales", "handover-leaver");
        await MoveAsync(api, workspace, leaving.Id, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var unit = await UnitAsync(api, workspace, leaving.Id, "Leaver's unit");
        var lead = await SeedLeadAsync(workspace, leaving.Id, unit, "Leaver's customer");

        // The account is emptied: its enquiries move inside its own team, not to another team's broker. The API
        // refuses to switch an account off while it still holds open enquiries, and names this route instead.
        var off = await api.PatchAsync($"/api/admin/users/{leaving.Id}/active", new { isActive = false },
            workspace.Token, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, off.StatusCode);

        var handover = await api.PostAsync($"/api/admin/users/{leaving.Id}/handover", new { }, workspace.Token,
            workspace.Slug);
        Assert.True(handover.IsSuccessStatusCode, await handover.TextAsync());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var moved = await db.Leads.IgnoreQueryFilters().AsNoTracking().FirstAsync(row => row.Id == lead);
        Assert.Equal(workspace.ManagerA, moved.OwnerId);
        Assert.NotEqual(workspace.BrokerB, moved.OwnerId);
    }
    [Fact]
    public async Task A_manager_reads_their_team_s_contracts_and_no_other_team_s()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Paper A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Paper B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var unitA = await UnitAsync(api, workspace, workspace.BrokerA, "Paper unit A");
        var unitB = await UnitAsync(api, workspace, workspace.BrokerB, "Paper unit B");
        var tag = Guid.NewGuid().ToString("N")[..6];

        var brokerAsContract = await SeedContractAsync(workspace, workspace.BrokerA, unitA, workspace.BrokerA, $"A-{tag}");
        var waitingContract = await SeedContractAsync(workspace, null, unitA, workspace.ManagerA, $"W-{tag}");
        var brokerBsContract = await SeedContractAsync(workspace, workspace.BrokerB, unitB, workspace.BrokerB, $"B-{tag}");

        // The list: the team's paper, plus what nobody has picked up on the team's units.
        var list = await api.GetAsync("/api/admin/contracts", workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listed = (await list.BodyAsync()).EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(brokerAsContract, listed);
        Assert.Contains(waitingContract, listed);
        Assert.DoesNotContain(brokerBsContract, listed);

        // A broker reads their own contract and not the one waiting for an owner.
        var brokerList = await api.GetAsync("/api/admin/contracts", workspace.BrokerAToken, workspace.Slug);
        var brokerListed = (await brokerList.BodyAsync()).EnumerateArray()
            .Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(brokerAsContract, brokerListed);
        Assert.DoesNotContain(waitingContract, brokerListed);
        Assert.DoesNotContain(brokerBsContract, brokerListed);

        // The id is not a way around the list: read, status, documents and the pdf all answer as if it were absent.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/{brokerBsContract}", workspace.ManagerAToken, workspace.Slug))
                .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PatchAsync($"/api/admin/contracts/{brokerBsContract}/status", new { status = "issued" },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/{brokerBsContract}/documents", workspace.ManagerAToken,
                workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/contracts/{brokerBsContract}/pdf", workspace.ManagerAToken,
                workspace.Slug)).StatusCode);

        // Handing paper out is inside the team, in both directions.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PutAsync($"/api/admin/contracts/{brokerBsContract}/owner", new { ownerId = workspace.BrokerA },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await api.PutAsync($"/api/admin/contracts/{brokerAsContract}/owner", new { ownerId = workspace.BrokerB },
                workspace.ManagerAToken, workspace.Slug)).StatusCode);

        // The admin reads and hands out across both teams.
        var adminList = (await (await api.GetAsync("/api/admin/contracts", workspace.Token, workspace.Slug)).BodyAsync())
            .EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(brokerAsContract, adminList);
        Assert.Contains(brokerBsContract, adminList);
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync($"/api/admin/contracts/{brokerBsContract}", workspace.Token, workspace.Slug)).StatusCode);
    }
    [Fact]
    public async Task The_reports_and_the_overview_count_the_team_and_the_admin_gets_a_row_per_team()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Report A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Report B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var unitA = await UnitAsync(api, workspace, workspace.BrokerA, "Report unit A");
        var unitB = await UnitAsync(api, workspace, workspace.BrokerB, "Report unit B");
        await SeedLeadAsync(workspace, workspace.BrokerA, unitA, "Report customer A");
        await SeedLeadAsync(workspace, workspace.BrokerB, unitB, "Report customer B");

        // The manager's report is their team's, and says so.
        var reports = await (await api.GetAsync("/api/admin/reports", workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.Equal("team", reports.GetProperty("scope").GetString());

        var unitsOnTheMap = reports.GetProperty("map").EnumerateArray()
            .Where(point => point.GetProperty("kind").GetString() == "property")
            .Select(point => point.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(unitA, unitsOnTheMap);
        Assert.DoesNotContain(unitB, unitsOnTheMap);

        var leaderboard = reports.GetProperty("leaderboard").EnumerateArray()
            .Select(row => row.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(workspace.BrokerA, leaderboard);
        Assert.DoesNotContain(workspace.BrokerB, leaderboard);

        // A comparison of one team says nothing, so the manager's payload carries no rows for it.
        Assert.Empty(reports.GetProperty("teams").EnumerateArray());

        // The overview counts the same team: fewer units than the workspace, and more than none. The number is real;
        // what made it a lie before was that nothing on the tile said whose it was, so it read as the workspace's.
        var overview = await (await api.GetAsync("/api/admin/overview", workspace.ManagerAToken, workspace.Slug)).BodyAsync();
        Assert.Equal("team", overview.GetProperty("scope").GetString());
        Assert.True(overview.GetProperty("properties").GetInt32() >= 1);
        Assert.Equal("team", overview.GetProperty("propertiesScope").GetString());
        Assert.Equal(2, overview.GetProperty("users").GetInt32());
        Assert.Equal("team", overview.GetProperty("usersScope").GetString());

        var adminOverview = await (await api.GetAsync("/api/admin/overview", workspace.Token, workspace.Slug)).BodyAsync();
        Assert.Equal("workspace", adminOverview.GetProperty("scope").GetString());
        Assert.True(adminOverview.GetProperty("properties").GetInt32() > overview.GetProperty("properties").GetInt32(),
            "the admin still reads every unit in the workspace");
        Assert.Equal("workspace", adminOverview.GetProperty("propertiesScope").GetString());

        // The admin's report carries one row per team: the units they work and the enquiries they own.
        var adminReports = await (await api.GetAsync("/api/admin/reports", workspace.Token, workspace.Slug)).BodyAsync();
        var teams = adminReports.GetProperty("teams").EnumerateArray()
            .Select(row => new
            {
                Id = row.GetProperty("id").GetGuid(),
                Name = row.GetProperty("name").GetString(),
                Manager = row.GetProperty("manager").GetString(),
                Units = row.GetProperty("units").GetInt32(),
                Leads = row.GetProperty("leads").GetInt32()
            })
            .ToList();

        var rowA = teams.Single(row => row.Id == teamA);
        var rowB = teams.Single(row => row.Id == teamB);
        Assert.Equal("Report A", rowA.Name);
        Assert.Equal("Scope manager-a", rowA.Manager);
        Assert.True(rowA.Units >= 1 && rowB.Units >= 1);
        Assert.True(rowA.Leads >= 1 && rowB.Leads >= 1);
        // The team's row on the admin's dashboard and the team's own report agree about how many units it works.
        Assert.Equal(Kpi(reports, "properties"), rowA.Units.ToString());
    }

    /// <summary>The Monday an ISO week label such as 2026-W50 stands for.</summary>
    private static DateOnly WeekStart(string label) =>
        DateOnly.FromDateTime(ISOWeek.ToDateTime(
            int.Parse(label[..4], CultureInfo.InvariantCulture),
            int.Parse(label.Substring(6), CultureInfo.InvariantCulture), DayOfWeek.Monday));

    [Fact]
    public async Task The_chart_has_a_day_and_a_week_series_beside_the_month()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var now = DateTimeOffset.UtcNow;
        await SeedLeadAsync(workspace, null, null, "Chart customer");
        // Closed today, opened three months ago: the chart credits the close to today, not to the month it arrived in.
        await SeedClosedLeadAsync(workspace, now.AddMonths(-3), now);

        var reports = await (await api.GetAsync("/api/admin/reports", workspace.Token, workspace.Slug)).BodyAsync();
        var series = reports.GetProperty("series");
        var daily = series.GetProperty("daily").EnumerateArray().ToList();
        var weekly = series.GetProperty("weekly").EnumerateArray().ToList();
        var monthly = series.GetProperty("monthly").EnumerateArray().ToList();

        // A fixed window with every bucket present: a quiet day is a zero, not a gap.
        Assert.Equal(90, daily.Count);
        Assert.Equal(12, weekly.Count);
        Assert.Equal(reports.GetProperty("monthly").GetArrayLength(), monthly.Count);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        Assert.Equal(today.ToString("yyyy-MM-dd"), daily[^1].GetProperty("period").GetString());
        Assert.True(daily[^1].GetProperty("leads").GetInt32() >= 1);
        Assert.True(daily[^1].GetProperty("closed").GetInt32() >= 1);

        var monday = today.ToDateTime(TimeOnly.MinValue);
        var week = $"{ISOWeek.GetYear(monday)}-W{ISOWeek.GetWeekOfYear(monday):00}";
        Assert.Equal(week, weekly[^1].GetProperty("period").GetString());
        Assert.True(weekly[^1].GetProperty("leads").GetInt32() >= 1);
        Assert.True(weekly[^1].GetProperty("closed").GetInt32() >= 1);

        // The days run on without a break, and the week series is the last twelve Mondays.
        for (var index = 1; index < daily.Count; index++)
            Assert.Equal(
                DateOnly.ParseExact(daily[index - 1].GetProperty("period").GetString()!, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture).AddDays(1),
                DateOnly.ParseExact(daily[index].GetProperty("period").GetString()!, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture));
        for (var index = 1; index < weekly.Count; index++)
            Assert.Equal(7, WeekStart(weekly[index].GetProperty("period").GetString()!).DayNumber -
                WeekStart(weekly[index - 1].GetProperty("period").GetString()!).DayNumber);

        // The same three readings at the month grain: the close lands in this month, not the one it arrived in.
        var thisMonth = today.ToString("yyyy-MM");
        var opened = DateOnly.FromDateTime(now.AddMonths(-3).UtcDateTime).ToString("yyyy-MM");
        Assert.True(monthly.Single(row => row.GetProperty("period").GetString() == thisMonth)
            .GetProperty("closed").GetInt32() >= 1);
        Assert.Equal(0, monthly.Single(row => row.GetProperty("period").GetString() == opened)
            .GetProperty("closed").GetInt32());
    }
    [Fact]
    public async Task A_manager_cannot_take_another_team_s_appointment_or_the_enquiry_with_it()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Take A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Take B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        // Team B's appointment, with the customer's enquiry travelling with it.
        var lead = await SeedLeadAsync(workspace, workspace.BrokerB, null, "Team B customer");
        var appointment = await SeedAppointmentWithLeadAsync(workspace, workspace.BrokerB, lead, "Team B appointment");

        // Team A's manager tries to take it for their own broker, by id.
        var attempt = await api.PutAsync($"/api/admin/viewings/{appointment}/owner",
            new { ownerId = workspace.BrokerA }, workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, attempt.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var after = await db.Viewings.IgnoreQueryFilters().AsNoTracking().FirstAsync(row => row.Id == appointment);
        Assert.Equal(workspace.BrokerB, after.OwnerId);
        // The enquiry does not follow an appointment that never moved.
        var leadAfter = await db.Leads.IgnoreQueryFilters().AsNoTracking().FirstAsync(row => row.Id == lead);
        Assert.Equal(workspace.BrokerB, leadAfter.OwnerId);

        // Their own team's appointment still moves, so the refusal is about the row and not about the route.
        var own = await SeedAppointmentAsync(workspace, workspace.BrokerA, "Team A appointment");
        var moved = await api.PutAsync($"/api/admin/viewings/{own}/owner", new { ownerId = workspace.ManagerA },
            workspace.ManagerAToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
    }
    [Fact]
    public async Task A_manager_s_audience_is_their_team_s_and_not_the_workspace_s()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Mail A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Mail B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var unitA = await UnitAsync(api, workspace, workspace.BrokerA, "Mail unit A");
        var unitB = await UnitAsync(api, workspace, workspace.BrokerB, "Mail unit B");
        await SeedLeadAsync(workspace, workspace.BrokerA, unitA, "Mail customer A");
        await SeedLeadAsync(workspace, workspace.BrokerB, unitB, "Mail customer B");

        // The group a manager would mail is their team: their people and the enquiries their people own.
        var managerAudience = await (await api.GetAsync("/api/admin/audiences", workspace.ManagerAToken, workspace.Slug))
            .BodyAsync();
        var adminAudience = await (await api.GetAsync("/api/admin/audiences", workspace.Token, workspace.Slug)).BodyAsync();

        Assert.Equal(2, managerAudience.GetProperty("users").GetInt32());
        Assert.True(adminAudience.GetProperty("users").GetInt32() > managerAudience.GetProperty("users").GetInt32(),
            "the admin's audience is the whole workspace");
        Assert.True(managerAudience.GetProperty("leads").GetInt32() >= 1);
        Assert.True(adminAudience.GetProperty("leads").GetInt32() > managerAudience.GetProperty("leads").GetInt32(),
            "the other team's enquiries are not in this manager's audience");

        // The campaign desk asks the same boundary: the list answers, and an id that is not theirs is not there.
        Assert.Equal(HttpStatusCode.OK,
            (await api.GetAsync("/api/admin/campaigns", workspace.ManagerAToken, workspace.Slug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/admin/campaigns/{Guid.NewGuid()}", workspace.ManagerAToken, workspace.Slug))
                .StatusCode);
    }

    [Fact]
    public async Task A_manager_s_campaign_reaches_their_team_and_nobody_from_another_team()
    {
        using var api = new Api(_factory);
        var workspace = await FixtureAsync(api);

        var teamA = await TeamAsync(api, workspace, "Send A", workspace.ManagerA);
        var teamB = await TeamAsync(api, workspace, "Send B", workspace.ManagerB);
        await MoveAsync(api, workspace, workspace.BrokerA, teamA);
        await MoveAsync(api, workspace, workspace.BrokerB, teamB);

        var leadA = await SeedLeadAsync(workspace, workspace.BrokerA, null, "Send customer A");
        var leadB = await SeedLeadAsync(workspace, workspace.BrokerB, null, "Send customer B");
        var emailA = await LeadEmailAsync(workspace, leadA);
        var emailB = await LeadEmailAsync(workspace, leadB);

        var subject = $"Team send {Guid.NewGuid().ToString("N")[..8]}";
        var created = await api.PostAsync("/api/admin/campaigns", new
        {
            name = "Team send", subject, audience = "everyone",
            blocks = new object[] { new { type = "hero", title = "Hello", text = "The body of the note" } }
        }, workspace.ManagerAToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        var id = (await created.BodyAsync()).GetProperty("id").GetGuid();

        var sent = await api.PostAsync($"/api/admin/campaigns/{id}/send", new { copyToMe = false },
            workspace.ManagerAToken, workspace.Slug);
        Assert.True(sent.IsSuccessStatusCode, await sent.TextAsync());

        // The send list itself, written by the worker: wait for it, then read who is on it.
        var recipients = new List<string>();
        for (var attempt = 0; attempt < 60 && recipients.Count == 0; attempt++)
        {
            var detail = await (await api.GetAsync($"/api/admin/campaigns/{id}", workspace.ManagerAToken, workspace.Slug))
                .BodyAsync();
            if (detail.TryGetProperty("recipients", out var rows) && rows.ValueKind == JsonValueKind.Array &&
                rows.GetArrayLength() > 0)
                recipients = rows.EnumerateArray().Select(row => row.GetProperty("email").GetString()!).ToList();
            else
                await Task.Delay(250);
        }

        Assert.NotEmpty(recipients);
        Assert.Contains(emailA, recipients);
        Assert.DoesNotContain(emailB, recipients);
    }
}
