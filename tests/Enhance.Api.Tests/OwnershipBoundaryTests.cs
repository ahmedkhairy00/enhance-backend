using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using Enhance.Api.Domain;
using Enhance.Api.Features.Ownership;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The boundary itself: who can see an owner's flat, who can see a company's listing, and what the database refuses
/// even when a service forgets to.
/// </summary>
public sealed class OwnershipBoundaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(2));
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly End = new(2026, 2, 28);

    [Fact]
    public async Task The_owner_tables_answer_nothing_without_an_owner()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, 5_000_000m);

        await using var db = harness.AsPlatform();

        // Fail closed: no owner, no rows. The seeder and the platform console reach these tables through
        // IgnoreQueryFilters, which is the only way in, and neither of them serves a page.
        Assert.Equal(0, await db.OwnerAccounts.CountAsync());
        Assert.Equal(0, await db.OwnerUnits.CountAsync());
        Assert.Equal(0, await db.UnitAppointments.CountAsync());
        Assert.Equal(1, await db.OwnerUnits.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task An_owner_request_cannot_read_a_company_listing()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, 5_000_000m);

        await using (var ownerDb = harness.AsOwner(harness.OwnerA))
            Assert.Equal(0, await ownerDb.Properties.CountAsync());

        // The same empty tenant without an owner is the platform's own context, and it still widens: the seeder and the
        // console depend on it. That is exactly why the owner clause had to be added to every tenant filter.
        await using (var platformDb = harness.AsPlatform())
            Assert.Equal(1, await platformDb.Properties.CountAsync());
    }

    [Fact]
    public async Task An_owner_sees_his_own_units_and_never_another_owners()
    {
        await using var harness = new OwnershipHarness();

        await using (var db = harness.AsPlatform())
        {
            db.OwnerUnits.Add(new OwnerUnit
            {
                OwnerAccountId = harness.OwnerB, ProjectName = "Sodic", Building = "C1", UnitNumber = "11",
                City = "Cairo", DedupKey = "u:sodic|c1|11", AreaSqm = 90, AskingPrice = 3_000_000m
            });
            await db.SaveChangesAsync();
        }

        await using var mine = harness.AsOwner(harness.OwnerA);
        var unit = Assert.Single(await mine.OwnerUnits.ToListAsync());
        Assert.Equal(harness.OwnerA, unit.OwnerAccountId);

        await using var theirs = harness.AsOwner(harness.OwnerB);
        Assert.Equal(harness.OwnerB, Assert.Single(await theirs.OwnerUnits.ToListAsync()).OwnerAccountId);
    }

    [Fact]
    public async Task A_company_sees_its_own_appointments_and_the_owner_sees_all_of_them()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        await harness.SeedAppointmentAsync(harness.CompanyB, AppointmentMode.Shared, Start, End);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var own = Assert.Single(await alpha.UnitAppointments.ToListAsync());
            Assert.Equal(harness.CompanyA, own.CompanyTenantId);
        }

        // The owner of the flat is the one party entitled to see the whole picture: who holds it, and how many.
        await using (var owner = harness.AsOwner(harness.OwnerA))
            Assert.Equal(2, await owner.UnitAppointments.CountAsync());
    }

    [Fact]
    public async Task A_company_sees_no_unit_until_it_holds_a_live_appointment()
    {
        await using var harness = new OwnershipHarness();

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var register = new UnitRegister(alpha, harness.OptionsAccessor);
            Assert.Null(await register.ForCompanyAsync(harness.CompanyA, harness.UnitId, Now));
        }

        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var register = new UnitRegister(alpha, harness.OptionsAccessor);
            var view = await register.ForCompanyAsync(harness.CompanyA, harness.UnitId, Now);
            Assert.NotNull(view);
            Assert.Equal(OwnershipHarness.AskingPrice, view!.AskingPrice);
        }

        // The same appointment, one day after the term: the projection is gone, and nothing had to be deleted.
        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var register = new UnitRegister(alpha, harness.OptionsAccessor);
            Assert.Null(await register.ForCompanyAsync(harness.CompanyA, harness.UnitId, new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(2))));
        }
    }

    [Fact]
    public async Task A_second_owner_cannot_register_a_unit_that_is_already_registered()
    {
        await using var harness = new OwnershipHarness();
        await using var db = harness.AsOwner(harness.OwnerB);
        var register = new UnitRegister(db, harness.OptionsAccessor);

        var outcome = await register.RegisterAsync(harness.OwnerB, new UnitDraft("Palm Hills", "B12", "304", null,
            "Cairo", "New Cairo", 145, 3, 2, 2, PropertyType.Apartment, 4_900_000m), Now);

        Assert.False(outcome.Ok);
        Assert.Equal(Domain.Validation.Refusals.UnitAlreadyRegistered, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task A_unit_with_no_identity_is_refused_rather_than_registered_twice()
    {
        await using var harness = new OwnershipHarness();
        await using var db = harness.AsOwner(harness.OwnerA);
        var register = new UnitRegister(db, harness.OptionsAccessor);

        var outcome = await register.RegisterAsync(harness.OwnerA,
            new UnitDraft(null, null, null, null, "Cairo", null, 0, null, null, null, PropertyType.Apartment, 1_000_000m), Now);

        Assert.Equal(Domain.Validation.Refusals.UnitNeedsIdentity, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task The_database_holds_one_live_exclusive_appointment_per_unit()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Exclusive, Start, End);

        await using var db = harness.AsPlatform();
        db.UnitAppointments.Add(new UnitAppointment
        {
            UnitId = harness.UnitId, OwnerAccountId = harness.OwnerA, CompanyTenantId = harness.CompanyB,
            BrokerUserId = harness.BrokerB, Mode = AppointmentMode.Exclusive, StartDate = Start, EndDate = End,
            CommissionPercent = 2.5m, Status = AppointmentStatus.Active, CreatedByUserId = harness.BrokerB
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task The_database_holds_one_first_enquiry_per_buyer_and_unit()
    {
        await using var harness = new OwnershipHarness();

        await using var db = harness.AsPlatform();
        for (var i = 0; i < 2; i++)
        {
            db.UnitEnquiries.Add(new UnitEnquiry
            {
                UnitId = harness.UnitId, OwnerAccountId = harness.OwnerA, CompanyTenantId = harness.CompanyA,
                BuyerName = "Buyer", BuyerKey = "p:201000000000", IsFirstForBuyer = true,
                LeadOwnerTenantId = harness.CompanyA
            });
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}

/// <summary>
/// The one test that goes through a real request: an owner's token must not become a workspace token by arriving on a
/// workspace route. The model is separated from the workspace on purpose, and this is where the separation is proved
/// rather than described.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OwnerTokenBoundaryTests
{
    private readonly ApiFactory _factory;

    public OwnerTokenBoundaryTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task An_owner_token_is_refused_on_a_workspace_route()
    {
        using var api = new Api(_factory);

        var response = await api.GetAsync("/api/auth/me", OwnerToken(Guid.NewGuid()), ApiFactory.AlphaSlug);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.BodyAsync();
        Assert.Contains("owner", body.GetProperty("detail").GetString());
    }

    /// <summary>A token signed with the suite's own key, carrying the owner claim and no tenant claim.</summary>
    private static string OwnerToken(Guid ownerAccountId)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, ownerAccountId.ToString()),
            new(ClaimTypes.NameIdentifier, ownerAccountId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(OwnerClaims.OwnerClaim, ownerAccountId.ToString())
        };

        var token = new JwtSecurityToken(
            issuer: "https://enhance-api.local",
            audience: "enhance-web",
            claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes("test-signing-key-0123456789-0123456789-0123456789")),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
